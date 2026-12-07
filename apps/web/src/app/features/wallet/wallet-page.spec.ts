import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import type { ComponentFixture } from '@angular/core/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';

import type { WalletEntryPage, WalletSummary } from '../../core/wallet/wallet.api';
import { WalletPage } from './wallet-page';

const fresh: WalletSummary = {
  balance: 0,
  held: 0,
  available: 0,
  earned: 0,
  spent: 0,
  bootstrapMinutes: 120,
  bootstrap: null,
  awaitingConfirmation: [],
};

const history: WalletEntryPage = {
  items: [
    {
      id: 'e2',
      journalId: 'aaaaaaaa-0000-4000-8000-000000000002',
      kind: 'session_settlement',
      postingType: 'spend',
      deltaMinutes: -60,
      balanceAfter: 60,
      memo: 'Session of 60 minutes',
      postedAt: '2027-03-27T16:00:00Z',
      sessionId: 's1',
      exchangeId: 'x1',
      counterpart: { id: 'tomas', displayName: 'Tomás R.' },
    },
    {
      id: 'e1',
      journalId: 'aaaaaaaa-0000-4000-8000-000000000001',
      kind: 'bootstrap_grant',
      postingType: 'grant',
      deltaMinutes: 120,
      balanceAfter: 120,
      memo: 'Bootstrap credits for a new member',
      postedAt: '2027-03-20T09:00:00Z',
      sessionId: null,
      exchangeId: null,
      counterpart: null,
    },
  ],
  total: 2,
  limit: 20,
  offset: 0,
};

describe('WalletPage', () => {
  let fixture: ComponentFixture<WalletPage>;
  let http: HttpTestingController;
  let el: HTMLElement;

  async function settle(): Promise<void> {
    for (let i = 0; i < 3; i++) {
      await new Promise((resolve) => setTimeout(resolve));
      await fixture.whenStable();
    }
  }

  async function render(summary: WalletSummary, entries: WalletEntryPage, offset?: string): Promise<void> {
    await TestBed.configureTestingModule({
      imports: [WalletPage],
      providers: [provideZonelessChangeDetection(), provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(WalletPage);
    // The router binds every query-string input, absent ones as undefined.
    fixture.componentRef.setInput('offset', offset);
    el = fixture.nativeElement as HTMLElement;
    document.body.appendChild(el);
    fixture.detectChanges();
    http.expectOne('/api/v1/wallet').flush(summary);
    const list = http.expectOne((r) => r.url === '/api/v1/wallet/entries');
    expect(list.request.params.get('offset')).toBe(offset ?? '0');
    list.flush(entries);
    await settle();
  }

  afterEach(() => {
    http.verify();
    el.remove();
  });

  it('offers the labelled starting credits once and shows them after claiming', async () => {
    await render(fresh, { items: [], total: 0, limit: 20, offset: 0 });
    expect(el.textContent).toContain('No entries yet.');
    const claim = Array.from(el.querySelectorAll('button')).find((b) => b.textContent?.trim() === 'Claim starting credits');
    claim?.click();
    const request = http.expectOne('/api/v1/wallet/bootstrap');
    expect(request.request.method).toBe('POST');
    request.flush({ ...fresh, balance: 120, available: 120, bootstrap: { journalId: 'j1', minutes: 120, postedAt: '2027-03-20T09:00:00Z' } });
    await settle();
    http.expectOne((r) => r.url === '/api/v1/wallet/entries').flush({ ...history, items: [history.items[1]], total: 1 });
    await settle();
    expect(el.querySelector('#wallet-status')?.textContent).toContain('2 h of starting credits added');
    expect(el.querySelector('[data-testid="balance"]')?.textContent).toBe('2 h');
    expect(el.textContent).not.toContain('Claim starting credits');
    expect(el.textContent).toContain('Starting credits from the community pool');
  });

  it('lists entries newest first with the balance after each and pending settlements', async () => {
    await render(
      {
        ...fresh,
        balance: 60,
        held: 60,
        available: 0,
        spent: 60,
        bootstrap: { journalId: 'j1', minutes: 120, postedAt: '2027-03-20T09:00:00Z' },
        awaitingConfirmation: [
          { sessionId: 's2', exchangeId: 'x2', minutes: 60, deltaMinutes: -60, end: '2027-03-28T15:00:00Z', confirmedByMe: false, confirmedByOther: true },
        ],
      },
      history,
    );
    const rows = Array.from(el.querySelectorAll('.wallet-entries tbody tr')).map((row) =>
      Array.from(row.querySelectorAll('td')).slice(1).map((cell) => cell.textContent?.trim().replace(/\s+/g, ' ')),
    );
    expect(rows).toEqual([
      ['Learned from Tomás R. · journal aaaaaaaa', '−1 h', '1 h'],
      ['Starting credits from the community pool · journal aaaaaaaa', '+2 h', '2 h'],
    ]);
    expect(el.querySelector('[data-testid="available"]')?.textContent).toBe('0 min');
    expect(el.textContent).toContain('the other member confirmed, waiting for you');
    expect(el.querySelector('a[href="/sessions/s2"]')).not.toBeNull();
    expect(el.textContent).not.toContain('Claim starting credits');
  });

  it('reads the page offset from the URL', async () => {
    await render({ ...fresh, bootstrap: { journalId: 'j1', minutes: 120, postedAt: '2027-03-20T09:00:00Z' } }, { ...history, total: 45, offset: 20 }, '20');
    const buttons = Array.from(el.querySelectorAll('.pager button')) as HTMLButtonElement[];
    expect(buttons.map((b) => [b.textContent?.trim(), b.disabled])).toEqual([
      ['Newer', false],
      ['Older', false],
    ]);
  });
});
