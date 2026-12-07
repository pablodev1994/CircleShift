import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import type { ComponentFixture } from '@angular/core/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';

import { SessionService } from '../../core/auth/session.service';
import { BOOKED } from '../../core/wallet/fixtures';
import type { BookedSession } from '../../core/wallet/wallet.api';
import { SessionDetail } from './session-detail';

/** The fixture's session has ended (it is in the past for the test clock). */
const ended: BookedSession = BOOKED;

describe('SessionDetail', () => {
  let fixture: ComponentFixture<SessionDetail>;
  let http: HttpTestingController;
  let el: HTMLElement;

  async function settle(): Promise<void> {
    for (let i = 0; i < 3; i++) {
      await new Promise((resolve) => setTimeout(resolve));
      await fixture.whenStable();
    }
  }

  async function render(as: string, session: BookedSession | null): Promise<void> {
    await TestBed.configureTestingModule({
      imports: [SessionDetail],
      providers: [provideZonelessChangeDetection(), provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    const loading = TestBed.inject(SessionService).load();
    http.expectOne('/api/v1/auth/me').flush({ id: as, displayName: as, roles: [], permissions: [] });
    await loading;
    fixture = TestBed.createComponent(SessionDetail);
    fixture.componentRef.setInput('id', session?.id ?? 'missing');
    el = fixture.nativeElement as HTMLElement;
    document.body.appendChild(el);
    fixture.detectChanges();
    const request = http.expectOne(`/api/v1/sessions/${session?.id ?? 'missing'}`);
    if (session) request.flush(session);
    else request.flush({ code: 'session.not_found', message: 'No session with this id.' }, { status: 404, statusText: 'Not Found' });
    await settle();
  }

  function button(text: string): HTMLButtonElement | undefined {
    return Array.from(el.querySelectorAll('button')).find((b) => b.textContent?.trim() === text);
  }

  afterEach(() => {
    http.verify();
    el.remove();
  });

  it('shows both clocks and what the learner will spend', async () => {
    await render('laura', ended);
    expect(el.querySelector('h1')?.textContent).toBe('Session with Tomás R.');
    expect(el.textContent).toContain('Sat 21 Mar 2026, 09:00–10:00 (UTC-05:00)');
    expect(el.textContent).toContain('Sat 21 Mar 2026, 15:00–16:00 (UTC+01:00)');
    expect(el.querySelector('[data-testid="settlement"]')?.textContent).toContain('you spend 1 h of credits');
    expect(el.querySelector('[data-testid="confirmations"]')?.textContent).toBe('Neither of you has confirmed yet.');
  });

  it('confirms with the revision it read and reports the settlement', async () => {
    await render('tomas', { ...ended, confirmations: [{ memberId: 'laura', confirmedAt: '2026-03-21T15:10:00Z' }] });
    expect(el.textContent).toContain('Laura M. confirmed. Your confirmation settles the credits.');
    button('Confirm it took place')?.click();
    const request = http.expectOne('/api/v1/sessions/s1/confirm-completion');
    expect(request.request.body).toEqual({ revision: 1 });
    request.flush({
      ...ended,
      status: 'completed',
      revision: 3,
      confirmedByMe: true,
      settlement: 'settled',
      completedAt: '2026-03-21T16:00:00Z',
      settlementJournal: { journalId: 'j-123', postedAt: '2026-03-21T16:00:00Z' },
    });
    await settle();
    expect(el.querySelector('#session-status')?.textContent).toContain('the credits are settled');
    expect(el.querySelector('[data-testid="settlement"]')?.textContent).toBe('You earned 1 h of credits.');
    expect(el.textContent).toContain('j-123');
    expect(button('Confirm it took place')).toBeUndefined();
  });

  it('reloads after the other member confirmed at the same moment', async () => {
    await render('laura', ended);
    button('Confirm it took place')?.click();
    http
      .expectOne('/api/v1/sessions/s1/confirm-completion')
      .flush({ code: 'session.stale_revision', message: 'Changed.' }, { status: 409, statusText: 'Conflict' });
    await settle();
    http.expectOne('/api/v1/sessions/s1').flush({
      ...ended,
      revision: 2,
      confirmations: [{ memberId: 'tomas', confirmedAt: '2026-03-21T15:05:00Z' }],
    });
    await settle();
    expect(el.querySelector('.form-error')?.textContent).toContain('confirmed at the same moment');
    expect(el.textContent).toContain('Tomás R. confirmed.');
    expect(button('Confirm it took place')).toBeDefined();
  });

  it('waits for the other member after confirming', async () => {
    await render('laura', { ...ended, confirmedByMe: true, confirmations: [{ memberId: 'laura', confirmedAt: '2026-03-21T15:05:00Z' }] });
    expect(el.textContent).toContain('Waiting for the other member');
    expect(button('Confirm it took place')).toBeUndefined();
  });

  it('offers nothing to confirm before the session ends', async () => {
    const tomorrow = new Date(Date.now() + 24 * 3600 * 1000);
    tomorrow.setUTCMinutes(0, 0, 0);
    const end = new Date(tomorrow.getTime() + 3600 * 1000);
    await render('laura', { ...ended, start: tomorrow.toISOString(), end: end.toISOString() });
    expect(el.textContent).toContain('You can confirm it took place once it ends.');
    expect(button('Confirm it took place')).toBeUndefined();
  });

  it('shows a uniform not-found page', async () => {
    await render('laura', null);
    expect(el.querySelector('h1')?.textContent).toBe('Session not found');
  });
});
