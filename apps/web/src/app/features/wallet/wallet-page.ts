import type { OnChanges } from '@angular/core';
import { ChangeDetectionStrategy, Component, inject, input, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';

import { focusWhenPresent } from '../../core/a11y/focus';
import { toApiError } from '../../core/api/api-error';
import { formatInstant } from '../../core/exchanges/exchange-rules';
import { formatMinutes } from '../../core/posts/post-rules';
import type { WalletEntryPage, WalletSummary } from '../../core/wallet/wallet.api';
import { WalletApi } from '../../core/wallet/wallet.api';
import { entryDescription, formatCredits } from '../../core/wallet/wallet-rules';

const PAGE_SIZE = 20;

/**
 * The member's time-credit wallet: balance, what booked sessions hold, ended
 * sessions waiting for confirmations, the one-time starting credits and every
 * ledger entry with the balance after it. The page offset lives in the URL.
 */
@Component({
  selector: 'cs-wallet-page',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section aria-labelledby="wallet-title">
      <h1 id="wallet-title">Wallet</h1>
      <p class="field-hint">Credits are minutes. You earn them by teaching and spend them by learning; nobody can buy them.</p>

      <p class="status" role="status" id="wallet-status" tabindex="-1">{{ notice() }}</p>
      @if (error(); as message) {
        <div class="form-error" role="alert">
          <p>{{ message }}</p>
          <button type="button" class="button-secondary" (click)="load()">Try again</button>
        </div>
      }

      @if (summary(); as wallet) {
        <dl class="facts wallet-totals">
          <dt>Balance</dt>
          <dd data-testid="balance">{{ minutes(wallet.balance) }}</dd>
          <dt>Held by booked sessions</dt>
          <dd data-testid="held">{{ minutes(wallet.held) }}</dd>
          <dt>Free to book</dt>
          <dd data-testid="available">{{ minutes(wallet.available) }}</dd>
          <dt>Earned teaching</dt>
          <dd>{{ minutes(wallet.earned) }}</dd>
          <dt>Spent learning</dt>
          <dd>{{ minutes(wallet.spent) }}</dd>
        </dl>

        @if (wallet.bootstrap; as grant) {
          <p class="field-hint">You received {{ minutes(grant.minutes) }} of starting credits on {{ when(grant.postedAt) }}.</p>
        } @else {
          <div class="notice">
            <p>
              New members can claim {{ minutes(wallet.bootstrapMinutes) }} of starting credits once, from the community pool,
              to book their first sessions. They are labelled as starting credits in your history.
            </p>
            <button type="button" class="button" [disabled]="busy()" (click)="claim()">Claim starting credits</button>
          </div>
        }

        @if (wallet.awaitingConfirmation.length > 0) {
          <h2 id="pending-title">Waiting for confirmation</h2>
          <p class="field-hint">These sessions have ended. Their credits move once both of you confirm they took place.</p>
          <ul class="plain-list" aria-labelledby="pending-title">
            @for (pending of wallet.awaitingConfirmation; track pending.sessionId) {
              <li>
                <a [routerLink]="['/sessions', pending.sessionId]">Session that ended {{ when(pending.end) }}</a>
                · {{ credits(pending.deltaMinutes) }} ·
                @if (pending.confirmedByMe) {
                  you confirmed, waiting for the other member
                } @else if (pending.confirmedByOther) {
                  the other member confirmed, waiting for you
                } @else {
                  waiting for both of you
                }
              </li>
            }
          </ul>
        }
      }

      <h2 id="history-title">History</h2>
      @if (entries(); as page) {
        @if (page.items.length === 0) {
          <p>No entries yet.</p>
        } @else {
          <div class="table-scroll" tabindex="0" role="region" aria-labelledby="history-title">
            <table class="wallet-entries">
              <thead>
                <tr>
                  <th scope="col">When</th>
                  <th scope="col">What</th>
                  <th scope="col">Change</th>
                  <th scope="col">Balance after</th>
                </tr>
              </thead>
              <tbody>
                @for (entry of page.items; track entry.id) {
                  <tr [attr.data-entry]="entry.postingType">
                    <td>{{ when(entry.postedAt) }}</td>
                    <td>
                      @if (entry.sessionId) {
                        <a [routerLink]="['/sessions', entry.sessionId]">{{ describe(entry) }}</a>
                      } @else {
                        {{ describe(entry) }}
                      }
                      <span class="field-hint"> · journal <code>{{ entry.journalId.slice(0, 8) }}</code></span>
                    </td>
                    <td>{{ credits(entry.deltaMinutes) }}</td>
                    <td>{{ minutes(entry.balanceAfter) }}</td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
          @if (page.total > page.limit) {
            <nav class="pager" aria-label="Pages">
              <button type="button" class="button-secondary" [disabled]="page.offset === 0" (click)="go(page.offset - page.limit)">
                Newer
              </button>
              <button
                type="button"
                class="button-secondary"
                [disabled]="page.offset + page.limit >= page.total"
                (click)="go(page.offset + page.limit)"
              >
                Older
              </button>
            </nav>
          }
        }
      } @else if (!error()) {
        <p aria-live="polite">Loading your wallet…</p>
      }
    </section>
  `,
})
export class WalletPage implements OnChanges {
  private readonly api = inject(WalletApi);
  private readonly router = inject(Router);

  /** Query string (component input binding). */
  readonly offset = input<string>();

  protected readonly minutes = (value: number): string => (value < 0 ? `−${formatMinutes(-value)}` : formatMinutes(value));
  protected readonly credits = formatCredits;
  protected readonly describe = entryDescription;
  protected readonly when = (iso: string): string => formatInstant(iso);

  protected readonly summary = signal<WalletSummary | null>(null);
  protected readonly entries = signal<WalletEntryPage | null>(null);
  protected readonly error = signal<string | null>(null);
  protected readonly notice = signal('');
  protected readonly busy = signal(false);

  ngOnChanges(): void {
    void this.load();
  }

  protected go(offset: number): void {
    void this.router.navigate([], { queryParams: { offset: offset > 0 ? offset : null }, queryParamsHandling: 'merge' });
  }

  protected async claim(): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    try {
      const before = this.summary()?.bootstrap;
      const updated = await this.api.claimBootstrap();
      this.summary.set(updated);
      this.notice.set(
        before || !updated.bootstrap
          ? 'You already had your starting credits.'
          : `${formatMinutes(updated.bootstrap.minutes)} of starting credits added to your wallet.`,
      );
      this.entries.set(await this.api.entries(0, PAGE_SIZE));
    } catch (error) {
      this.error.set(toApiError(error).message);
    } finally {
      this.busy.set(false);
      void focusWhenPresent(this.error() ? '.form-error' : '#wallet-status');
    }
  }

  protected async load(): Promise<void> {
    this.error.set(null);
    const offset = Number.parseInt(this.offset() ?? '0', 10);
    try {
      const [summary, entries] = await Promise.all([
        this.api.get(),
        this.api.entries(Number.isFinite(offset) && offset > 0 ? offset : 0, PAGE_SIZE),
      ]);
      this.summary.set(summary);
      this.entries.set(entries);
    } catch (error) {
      this.summary.set(null);
      this.entries.set(null);
      this.error.set(toApiError(error).message);
    }
  }
}
