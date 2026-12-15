import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import type { ComponentFixture } from '@angular/core/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';

import type { CommunityReport } from '../../core/metrics/metrics.api';
import { ActivityDashboard } from './activity-dashboard';

const report: CommunityReport = {
  policy: 'community-metrics.v1',
  minimumGroupSize: 5,
  generatedAt: '2026-12-15T10:00:00Z',
  weeks: [
    {
      weekStart: '2026-12-07',
      complete: true,
      invitationsSent: 14,
      sessionsCompleted: null,
      minutesExchanged: null,
      activeMembers: 22,
      newMembers: 6,
      eventReservations: 9,
      eventsHeld: 2,
      seatsOffered: 16,
      seatsFilled: 9,
      fillRate: 0.563,
    },
    {
      weekStart: '2026-12-14',
      complete: false,
      invitationsSent: 0,
      sessionsCompleted: 0,
      minutesExchanged: 0,
      activeMembers: null,
      newMembers: 0,
      eventReservations: 0,
      eventsHeld: 0,
      seatsOffered: 0,
      seatsFilled: 0,
      fillRate: null,
    },
  ],
  retention: [
    { weekStart: '2026-12-07', settled: false, members: 6, returned: null, rate: null },
    { weekStart: '2026-12-14', settled: false, members: 0, returned: null, rate: null },
  ],
};

describe('activity dashboard', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<ActivityDashboard>;
  let el: HTMLElement;

  async function settle(): Promise<void> {
    for (let i = 0; i < 3; i++) {
      await new Promise((resolve) => setTimeout(resolve));
      await fixture.whenStable();
    }
  }

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [ActivityDashboard],
      providers: [provideZonelessChangeDetection(), provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    http.verify();
    el.remove();
  });

  it('asks for the weeks in the URL and shows withheld figures as withheld', async () => {
    fixture = TestBed.createComponent(ActivityDashboard);
    fixture.componentRef.setInput('weeks', '12');
    el = fixture.nativeElement as HTMLElement;
    document.body.appendChild(el);
    fixture.detectChanges();
    const request = http.expectOne((candidate) => candidate.url === '/api/v1/metrics/community');
    expect(request.request.params.get('weeks')).toBe('12');
    request.flush(report);
    await settle();

    const rows = [...el.querySelectorAll('.activity-table tbody tr')].map((row) => row.textContent ?? '');
    expect(rows.length).toBe(2);
    expect(rows[0]).toContain('7 Dec 2026');
    expect(rows[0]).toContain('Withheld');
    expect(rows[0]).toContain('56 %');
    expect(rows[1]).toContain('(so far)');
    expect(el.querySelector('#headline-title')?.parentElement?.textContent).toContain('22');
    expect(el.textContent).toContain('Follow-up weeks not over');
    expect(el.textContent).toContain('3 withheld figures');
    expect(el.textContent).not.toMatch(/[0-9a-f]{8}-[0-9a-f]{4}-/);
  });

  it('falls back to 8 weeks for a bad link and shows API errors', async () => {
    fixture = TestBed.createComponent(ActivityDashboard);
    fixture.componentRef.setInput('weeks', '99');
    el = fixture.nativeElement as HTMLElement;
    document.body.appendChild(el);
    fixture.detectChanges();
    const request = http.expectOne((candidate) => candidate.url === '/api/v1/metrics/community');
    expect(request.request.params.get('weeks')).toBe('8');
    request.flush({ code: 'auth.forbidden', message: 'You need metrics.view.' }, { status: 403, statusText: 'Forbidden' });
    await settle();
    expect(el.querySelector('[role="alert"]')?.textContent).toContain('metrics.view');
  });
});
