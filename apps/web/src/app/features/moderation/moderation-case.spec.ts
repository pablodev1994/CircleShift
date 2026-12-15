import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import type { ComponentFixture } from '@angular/core/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';

import type { CaseDetail } from '../../core/moderation/moderation.api';
import { ModerationCase } from './moderation-case';

const evidence = 'Guitar basics, write to rosa@example.org\n\nPaid lessons only.';

const openCase: CaseDetail = {
  id: 'c1',
  targetKind: 'post',
  targetId: 'p1',
  subjectId: 'm1',
  subjectName: 'Rosa A.',
  status: 'open',
  version: 3,
  evidence,
  policyVersion: 'community-rules.v1',
  classifierStatus: 'ok',
  classifierModel: 'mock-keyword-v1',
  openedAt: '2026-12-15T10:00:00Z',
  reports: [
    {
      id: 'r1',
      reporterId: 'm2',
      reporterName: 'Ivo R.',
      reason: 'paid_service',
      note: 'Asks for money',
      policyVersion: 'community-rules.v1',
      createdAt: '2026-12-15T10:00:00Z',
    },
  ],
  suggestions: [
    { id: 's1', source: 'rules-v1', label: 'contact_sharing', confidence: null, start: 24, length: 16 },
    { id: 's2', source: 'mock-keyword-v1', label: 'paid_service', confidence: 0.64, start: 42, length: 12 },
  ],
  decision: null,
  appeal: null,
  canDecide: true,
  canDecideAppeal: false,
};

function must<T>(value: T | null | undefined): T {
  if (value === null || value === undefined) {
    throw new Error('Expected a value.');
  }
  return value;
}

describe('ModerationCase', () => {
  let fixture: ComponentFixture<ModerationCase>;
  let http: HttpTestingController;
  let el: HTMLElement;

  async function settle(): Promise<void> {
    for (let i = 0; i < 3; i++) {
      await new Promise((resolve) => setTimeout(resolve));
      await fixture.whenStable();
    }
  }

  async function render(detail: CaseDetail): Promise<void> {
    await TestBed.configureTestingModule({
      imports: [ModerationCase],
      providers: [provideZonelessChangeDetection(), provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(ModerationCase);
    fixture.componentRef.setInput('id', detail.id);
    el = fixture.nativeElement as HTMLElement;
    document.body.appendChild(el);
    fixture.detectChanges();
    http.expectOne(`/api/v1/moderation/cases/${detail.id}`).flush(detail);
    await settle();
  }

  afterEach(() => {
    http.verify();
    el.remove();
  });

  it('highlights suggested spans in the evidence and labels suggestions as automated', async () => {
    await render(openCase);

    const marks = [...el.querySelectorAll('mark.evidence-mark')];
    expect(marks.map((mark) => mark.firstChild?.textContent)).toEqual(['rosa@example.org', 'Paid lessons']);
    expect(marks[0]?.textContent).toContain('(suggested: Asking for or sharing contact details)');
    expect(el.querySelector('[data-testid="evidence"]')?.textContent?.replace(/ \(suggested: [^)]*\)/g, '')).toContain(evidence);
    expect(el.textContent).toContain('Automated');
    expect(el.textContent).toContain('64% model confidence');
    expect(el.textContent).toContain('rule match');
  });

  it('sends the chosen outcome, rule and the version it read', async () => {
    await render(openCase);

    const hide = must(el.querySelector<HTMLInputElement>('input[value="content_hidden"]'));
    hide.checked = true;
    hide.dispatchEvent(new Event('change'));
    await settle();
    // The first suggestion that fits the outcome is preselected; the moderator can change it.
    const select = must(el.querySelector<HTMLSelectElement>('#decision-reason'));
    expect(select.value).toBe('contact_sharing');
    select.value = 'paid_service';
    select.dispatchEvent(new Event('change'));
    must(el.querySelector<HTMLFormElement>('form.decision-form')).dispatchEvent(new Event('submit'));

    const request = http.expectOne('/api/v1/moderation/cases/c1/decision');
    expect(request.request.body).toEqual({ disposition: 'content_hidden', reason: 'paid_service', note: null, version: 3 });
    request.flush({
      ...openCase,
      status: 'decided',
      version: 4,
      canDecide: false,
      decision: {
        disposition: 'content_hidden',
        reason: 'paid_service',
        note: null,
        decidedById: 'me',
        decidedByName: 'Andrés P.',
        decidedAt: '2026-12-15T11:00:00Z',
        policyVersion: 'community-rules.v1',
      },
    } satisfies CaseDetail);
    await settle();

    expect(el.querySelector('[data-testid="decision-outcome"]')?.textContent).toContain('Content hidden');
    expect(el.querySelector('form.decision-form')).toBeNull();
  });

  it('offers a reload when the case changed meanwhile', async () => {
    await render(openCase);

    must(el.querySelector<HTMLFormElement>('form.decision-form')).dispatchEvent(new Event('submit'));
    const request = http.expectOne('/api/v1/moderation/cases/c1/decision');
    expect(request.request.body.reason).toBe('no_violation');
    request.flush(
      { code: 'moderation.stale_version', message: 'This case changed since you loaded it. Reload and try again.' },
      { status: 409, statusText: 'Conflict' },
    );
    await settle();

    expect(el.querySelector('[role="alert"]')?.textContent).toContain('changed since you loaded it');
    must(el.querySelector<HTMLButtonElement>('#case-error button')).click();
    http.expectOne('/api/v1/moderation/cases/c1').flush({ ...openCase, version: 4 });
    await settle();
    expect(el.querySelector('[role="alert"]')).toBeNull();
  });

  it('does not offer hiding for profiles or deciding a case the moderator reported', async () => {
    await render({ ...openCase, targetKind: 'profile', canDecide: false });

    expect(el.querySelector('input[value="content_hidden"]')).toBeNull();
    expect(el.querySelector('form.decision-form')).toBeNull();
    expect(el.textContent).toContain('another moderator decides it');
  });

  it('lets another moderator answer an appeal', async () => {
    await render({
      ...openCase,
      status: 'appealed',
      canDecide: false,
      canDecideAppeal: true,
      appeal: {
        id: 'a1',
        statement: 'The price was a typo.',
        status: 'pending',
        createdAt: '2026-12-15T12:00:00Z',
        decidedById: null,
        decidedByName: null,
        decidedAt: null,
        note: null,
      },
    });

    const note = must(el.querySelector<HTMLTextAreaElement>('#appeal-note'));
    note.value = 'Fixed by the author.';
    note.dispatchEvent(new Event('input'));
    must([...el.querySelectorAll<HTMLButtonElement>('button')].find((button) => button.textContent?.includes('Overturn'))).click();

    const request = http.expectOne('/api/v1/moderation/cases/c1/appeal/decision');
    expect(request.request.body).toEqual({ outcome: 'overturned', note: 'Fixed by the author.' });
    request.flush({ ...openCase, status: 'closed', canDecide: false });
    await settle();
    expect(el.querySelector('#case-status')?.textContent).toContain('overturned');
  });
});
