import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import type { ComponentFixture } from '@angular/core/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';

import { SessionService } from '../../core/auth/session.service';
import type { Exchange, SlotSuggestions } from '../../core/exchanges/exchanges.api';
import { ExchangeDetail } from './exchange-detail';

const base: Exchange = {
  id: 'x1',
  status: 'proposed',
  version: 1,
  post: { id: 'p1', kind: 'offer', title: 'Portrait lighting basics' },
  requester: { id: 'laura', displayName: 'Laura M.' },
  recipient: { id: 'tomas', displayName: 'Tomás R.' },
  providerId: 'tomas',
  sessionMinutes: 60,
  message: 'I would love to learn window light.',
  createdAt: '2027-03-24T10:00:00+00:00',
  updatedAt: '2027-03-24T10:00:00+00:00',
  expiresAt: '2027-03-31T10:00:00+00:00',
  respondedAt: null,
};

/** Slots around the European clock change (Sunday 28 March 2027); Bogotá stays at UTC-5. */
const suggestions: SlotSuggestions = {
  sessionMinutes: 60,
  windowStart: '2027-03-25T00:00:00+00:00',
  windowEnd: '2027-04-08T00:00:00+00:00',
  requester: { memberId: 'laura', timeZoneId: 'America/Bogota', hasAvailability: true },
  recipient: { memberId: 'tomas', timeZoneId: 'Europe/Madrid', hasAvailability: true },
  slots: [
    {
      start: '2027-03-27T14:00:00+00:00',
      end: '2027-03-27T15:00:00+00:00',
      requesterStart: '2027-03-27T09:00:00-05:00',
      requesterEnd: '2027-03-27T10:00:00-05:00',
      recipientStart: '2027-03-27T15:00:00+01:00',
      recipientEnd: '2027-03-27T16:00:00+01:00',
      clockChange: false,
    },
    {
      // On the day of the change itself the expanded window was flagged.
      start: '2027-03-28T08:00:00+00:00',
      end: '2027-03-28T09:00:00+00:00',
      requesterStart: '2027-03-28T03:00:00-05:00',
      requesterEnd: '2027-03-28T04:00:00-05:00',
      recipientStart: '2027-03-28T10:00:00+02:00',
      recipientEnd: '2027-03-28T11:00:00+02:00',
      clockChange: true,
    },
    {
      start: '2027-04-03T14:00:00+00:00',
      end: '2027-04-03T15:00:00+00:00',
      requesterStart: '2027-04-03T09:00:00-05:00',
      requesterEnd: '2027-04-03T10:00:00-05:00',
      recipientStart: '2027-04-03T16:00:00+02:00',
      recipientEnd: '2027-04-03T17:00:00+02:00',
      clockChange: false,
    },
  ],
};

describe('ExchangeDetail', () => {
  let fixture: ComponentFixture<ExchangeDetail>;
  let http: HttpTestingController;
  let el: HTMLElement;

  async function settle(): Promise<void> {
    for (let i = 0; i < 3; i++) {
      await new Promise((resolve) => setTimeout(resolve));
      await fixture.whenStable();
    }
  }

  async function signIn(id: string): Promise<void> {
    const loading = TestBed.inject(SessionService).load();
    http.expectOne('/api/v1/auth/me').flush({ id, displayName: id, roles: [], permissions: [] });
    await loading;
  }

  function flushLoad(exchange: Exchange): void {
    http.expectOne(`/api/v1/exchanges/${exchange.id}`).flush(exchange);
  }

  async function flushRest(exchange: Exchange, slots: SlotSuggestions | null = suggestions): Promise<void> {
    await settle();
    http.expectOne(`/api/v1/exchanges/${exchange.id}/events`).flush([
      { version: 1, actorId: 'laura', fromStatus: null, toStatus: 'proposed', reason: null, occurredAt: exchange.createdAt },
    ]);
    if (slots) http.expectOne((r) => r.url === `/api/v1/exchanges/${exchange.id}/slot-suggestions`).flush(slots);
    await settle();
  }

  async function render(as: 'laura' | 'tomas', exchange: Exchange = base): Promise<void> {
    await TestBed.configureTestingModule({
      imports: [ExchangeDetail],
      providers: [provideZonelessChangeDetection(), provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    await signIn(as);
    fixture = TestBed.createComponent(ExchangeDetail);
    fixture.componentRef.setInput('id', exchange.id);
    el = fixture.nativeElement as HTMLElement;
    document.body.appendChild(el);
    fixture.detectChanges();
    flushLoad(exchange);
    await flushRest(exchange, exchange.status === 'proposed' || exchange.status === 'accepted' ? suggestions : null);
  }

  function button(text: string): HTMLButtonElement {
    return must(Array.from(el.querySelectorAll('button')).find((b) => b.textContent?.trim() === text));
  }

  function must<T>(value: T | null | undefined): T {
    if (value === null || value === undefined) throw new Error('Element not found');
    return value;
  }

  afterEach(() => {
    http.verify();
    el.remove();
  });

  it('shows each slot in the viewer zone first, then the other member, then UTC', async () => {
    await render('laura');
    const rows = Array.from(el.querySelectorAll('.slots tbody tr')).map((row) =>
      Array.from(row.querySelectorAll('td')).map((cell) => cell.textContent?.trim()),
    );
    expect(must(el.querySelector('.slots thead')).textContent).toContain('Your time (America/Bogota)');
    expect(must(el.querySelector('.slots thead')).textContent).toContain("Tomás R.'s time (Europe/Madrid)");
    expect(rows[0]).toEqual([
      'Sat 27 Mar 2027, 09:00–10:00 (UTC-05:00)',
      'Sat 27 Mar 2027, 15:00–16:00 (UTC+01:00)',
      'Sat 27 Mar 2027, 14:00–15:00 (UTC)',
    ]);
    expect(rows[0]?.[0]).not.toContain('Clock change nearby');
    expect(rows[1]?.[0]).toContain('Clock change nearby');
    expect(rows[1]?.[1]).toBe('Sun 28 Mar 2027, 10:00–11:00 (UTC+02:00)');
    // Same UTC hour a week later: Madrid now reads 16:00, Bogotá still 09:00.
    expect(rows[2]?.[0]).toBe('Sat 3 Apr 2027, 09:00–10:00 (UTC-05:00)');
    expect(rows[2]?.[1]).toBe('Sat 3 Apr 2027, 16:00–17:00 (UTC+02:00)');
  });

  it('shows the recipient their own clock in the first column', async () => {
    await render('tomas');
    const first = Array.from(el.querySelectorAll('.slots tbody tr:first-child td')).map((cell) => cell.textContent?.trim());
    expect(must(el.querySelector('.slots thead')).textContent).toContain('Your time (Europe/Madrid)');
    expect(first[0]).toBe('Sat 27 Mar 2027, 15:00–16:00 (UTC+01:00)');
    expect(first[1]).toBe('Sat 27 Mar 2027, 09:00–10:00 (UTC-05:00)');
  });

  it('only offers the recipient accept and decline, and the requester withdraw', async () => {
    await render('laura');
    expect(el.textContent).toContain('Withdraw…');
    expect(el.textContent).not.toContain('Accept');
  });

  it('accepts with the version it was based on', async () => {
    await render('tomas');
    button('Accept').click();
    const request = http.expectOne('/api/v1/exchanges/x1/accept');
    expect(request.request.body).toEqual({ version: 1 });
    const accepted = { ...base, status: 'accepted' as const, version: 2, respondedAt: '2027-03-24T11:00:00+00:00' };
    request.flush(accepted);
    await flushRest(accepted);
    expect(must(el.querySelector('#exchange-status')).textContent).toContain('You accepted');
    expect(el.textContent).toContain('Cancel exchange…');
  });

  it('reloads after a 409 stale version and explains why', async () => {
    await render('tomas');
    button('Decline…').click();
    await settle();
    const reason = must(el.querySelector<HTMLInputElement>('#exchange-reason'));
    reason.value = 'Busy this month';
    reason.dispatchEvent(new Event('input'));
    button('Decline').click();
    const request = http.expectOne('/api/v1/exchanges/x1/decline');
    expect(request.request.body).toEqual({ version: 1, reason: 'Busy this month' });
    request.flush(
      { code: 'exchange.stale_version', message: 'This exchange changed.' },
      { status: 409, statusText: 'Conflict' },
    );
    await settle();
    const cancelled = { ...base, status: 'cancelled' as const, version: 2 };
    flushLoad(cancelled);
    await flushRest(cancelled, null);
    expect(must(el.querySelector('.form-error')).textContent).toContain('changed in another tab or by the other member');
    expect(el.textContent).toContain('Cancelled');
    expect(el.querySelector('[aria-label="Next step"]')).toBeNull();
  });

  it('books a suggested slot with the exchange version and explains a refusal for missing credits', async () => {
    const accepted = { ...base, status: 'accepted' as const, version: 2 };
    await render('laura', accepted);
    expect(el.textContent).toContain('either of you books it');
    must(el.querySelector<HTMLButtonElement>('button[aria-label="Book Sat 27 Mar 2027, 09:00–10:00 (UTC-05:00)"]')).click();
    const request = http.expectOne('/api/v1/sessions');
    expect(request.request.method).toBe('POST');
    expect(request.request.body).toEqual({ exchangeId: 'x1', exchangeVersion: 2, start: '2027-03-27T14:00:00+00:00' });
    request.flush(
      { code: 'credits.insufficient', message: 'The learner does not have 60 free credit minutes.' },
      { status: 409, statusText: 'Conflict' },
    );
    await settle();
    expect(must(el.querySelector('.form-error')).textContent).toContain('does not have enough free credits');
  });

  it('links a booked exchange to its session instead of suggesting times', async () => {
    const scheduled = { ...base, status: 'scheduled' as const, version: 3 };
    await TestBed.configureTestingModule({
      imports: [ExchangeDetail],
      providers: [provideZonelessChangeDetection(), provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    await signIn('laura');
    fixture = TestBed.createComponent(ExchangeDetail);
    fixture.componentRef.setInput('id', 'x1');
    el = fixture.nativeElement as HTMLElement;
    document.body.appendChild(el);
    fixture.detectChanges();
    flushLoad(scheduled);
    await settle();
    http.expectOne('/api/v1/exchanges/x1/events').flush([]);
    const list = http.expectOne((r) => r.url === '/api/v1/sessions');
    expect(list.request.params.get('exchangeId')).toBe('x1');
    list.flush({
      items: [
        {
          id: 's1',
          exchangeId: 'x1',
          status: 'scheduled',
          revision: 1,
          provider: { id: 'tomas', displayName: 'Tomás R.', timeZoneId: 'Europe/Madrid', localStart: '2027-03-27T15:00:00+01:00', localEnd: '2027-03-27T16:00:00+01:00' },
          learner: { id: 'laura', displayName: 'Laura M.', timeZoneId: 'America/Bogota', localStart: '2027-03-27T09:00:00-05:00', localEnd: '2027-03-27T10:00:00-05:00' },
          start: '2027-03-27T14:00:00+00:00',
          end: '2027-03-27T15:00:00+00:00',
          minutes: 60,
          scheduledById: 'laura',
          confirmations: [],
          confirmedByMe: false,
          createdAt: '2027-03-25T10:00:00+00:00',
          completedAt: null,
          cancelledAt: null,
          settlement: 'awaiting_confirmations',
          settlementJournal: null,
        },
      ],
      total: 1,
      limit: 5,
      offset: 0,
    });
    await settle();
    const link = must(el.querySelector<HTMLAnchorElement>('a[href="/sessions/s1"]'));
    expect(link.textContent?.trim()).toBe('Sat 27 Mar 2027, 09:00–10:00 (UTC-05:00)');
    expect(el.querySelector('.slots')).toBeNull();
    expect(el.textContent).toContain('Session booked');
    expect(el.textContent).toContain('Cancel exchange…');
  });

  it('tells the member to add availability when they have none', async () => {
    await TestBed.configureTestingModule({
      imports: [ExchangeDetail],
      providers: [provideZonelessChangeDetection(), provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    await signIn('laura');
    fixture = TestBed.createComponent(ExchangeDetail);
    fixture.componentRef.setInput('id', 'x1');
    el = fixture.nativeElement as HTMLElement;
    document.body.appendChild(el);
    fixture.detectChanges();
    flushLoad(base);
    await flushRest(base, { ...suggestions, requester: { ...suggestions.requester, hasAvailability: false }, slots: [] });
    expect(el.textContent).toContain('You have no weekly availability yet.');
    expect(el.textContent).toContain('No shared times in this period.');
  });

  it('shows a uniform not-found page for exchanges the member is not part of', async () => {
    await TestBed.configureTestingModule({
      imports: [ExchangeDetail],
      providers: [provideZonelessChangeDetection(), provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    }).compileComponents();
    fixture = TestBed.createComponent(ExchangeDetail);
    fixture.componentRef.setInput('id', 'nope');
    http = TestBed.inject(HttpTestingController);
    el = fixture.nativeElement as HTMLElement;
    document.body.appendChild(el);
    fixture.detectChanges();
    http.expectOne('/api/v1/exchanges/nope').flush({ code: 'exchange.not_found', message: 'No exchange with this id.' }, { status: 404, statusText: 'Not Found' });
    await settle();
    expect(el.querySelector('h1')?.textContent).toBe('Exchange not found');
  });
});
