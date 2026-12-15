import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import type { ComponentFixture } from '@angular/core/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';

import type { MemberDecision } from '../../core/moderation/moderation.api';
import { MyDecisions } from './my-decisions';
import { ReportButton } from './report-button';

const hidden: MemberDecision = {
  caseId: 'c1',
  targetKind: 'post',
  targetId: 'p1',
  evidence: 'Guitar basics',
  status: 'decided',
  disposition: 'content_hidden',
  reason: 'paid_service',
  note: 'Lessons are offered for money.',
  decidedAt: '2026-12-15T11:00:00Z',
  policyVersion: 'community-rules.v1',
  canAppeal: true,
  appeal: null,
};

function must<T>(value: T | null | undefined): T {
  if (value === null || value === undefined) {
    throw new Error('Expected a value.');
  }
  return value;
}

describe('moderation for members', () => {
  let http: HttpTestingController;
  let el: HTMLElement;

  async function settle(fixture: ComponentFixture<unknown>): Promise<void> {
    for (let i = 0; i < 3; i++) {
      await new Promise((resolve) => setTimeout(resolve));
      await fixture.whenStable();
    }
  }

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [MyDecisions, ReportButton],
      providers: [provideZonelessChangeDetection(), provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    http.verify();
    el.remove();
  });

  it('shows the outcome and rule, and appeals once with a statement', async () => {
    const fixture = TestBed.createComponent(MyDecisions);
    el = fixture.nativeElement as HTMLElement;
    document.body.appendChild(el);
    fixture.detectChanges();
    http.expectOne('/api/v1/members/me/moderation-decisions').flush([hidden]);
    await settle(fixture);

    expect(el.textContent).toContain('Content hidden');
    expect(el.textContent).toContain('Money or paid services');
    expect(el.textContent).toContain('Lessons are offered for money.');

    must([...el.querySelectorAll<HTMLButtonElement>('button')].find((button) => button.textContent?.includes('Appeal'))).click();
    await settle(fixture);
    const statement = must(el.querySelector<HTMLTextAreaElement>('#appeal-c1'));
    statement.value = 'short';
    statement.dispatchEvent(new Event('input'));
    must(el.querySelector('form')).dispatchEvent(new Event('submit'));
    await settle(fixture);
    expect(el.querySelector('[role="alert"]')?.textContent).toContain('at least 10 characters');

    statement.value = 'These are free sessions; the price was a typo.';
    statement.dispatchEvent(new Event('input'));
    must(el.querySelector('form')).dispatchEvent(new Event('submit'));
    const request = http.expectOne('/api/v1/members/me/moderation-decisions/c1/appeal');
    expect(request.request.body).toEqual({ statement: 'These are free sessions; the price was a typo.' });
    request.flush({
      ...hidden,
      status: 'appealed',
      canAppeal: false,
      appeal: { statement: 'These are free sessions; the price was a typo.', status: 'pending', createdAt: '2026-12-15T12:00:00Z', decidedAt: null, note: null },
    } satisfies MemberDecision);
    await settle(fixture);

    expect(el.textContent).toContain('Waiting for another moderator');
    expect([...el.querySelectorAll('button')].some((button) => button.textContent?.includes('Appeal'))).toBeFalse();
  });

  it('reports with a reason and confirms a repeated report', async () => {
    const fixture = TestBed.createComponent(ReportButton);
    fixture.componentRef.setInput('targetKind', 'post');
    fixture.componentRef.setInput('targetId', 'p1');
    el = fixture.nativeElement as HTMLElement;
    document.body.appendChild(el);
    fixture.detectChanges();
    await settle(fixture);

    must(el.querySelector<HTMLButtonElement>('button')).click();
    await settle(fixture);
    const reason = must(el.querySelector<HTMLSelectElement>('#report-p1-reason'));
    reason.value = 'other';
    reason.dispatchEvent(new Event('change'));
    must(el.querySelector('form')).dispatchEvent(new Event('submit'));
    await settle(fixture);
    expect(el.querySelector('[role="alert"]')?.textContent).toContain('Something else');

    const note = must(el.querySelector<HTMLTextAreaElement>('#report-p1-note'));
    note.value = 'Wants my address';
    note.dispatchEvent(new Event('input'));
    must(el.querySelector('form')).dispatchEvent(new Event('submit'));
    const request = http.expectOne('/api/v1/reports');
    expect(request.request.body).toEqual({ targetKind: 'post', targetId: 'p1', reason: 'other', note: 'Wants my address' });
    request.flush({ id: 'r1', created: false });
    await settle(fixture);

    expect(el.querySelector('[role="status"]')?.textContent).toContain('already reported');
  });
});
