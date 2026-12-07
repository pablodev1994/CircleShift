import type { OnChanges } from '@angular/core';
import { ChangeDetectionStrategy, Component, computed, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';

import { focusWhenPresent } from '../../core/a11y/focus';
import { toApiError } from '../../core/api/api-error';
import { SessionService } from '../../core/auth/session.service';
import { formatInstant, wallClockRange } from '../../core/exchanges/exchange-rules';
import { formatMinutes } from '../../core/posts/post-rules';
import type { BookedSession } from '../../core/wallet/wallet.api';
import { SessionsApi } from '../../core/wallet/wallet.api';
import {
  STAGE_LABELS,
  confirmationText,
  sessionProblem,
  sessionStage,
  settlementText,
  sides,
} from '../../core/wallet/wallet-rules';

/** Codes after which the page reloads the session, because it moved on. */
const RELOAD_CODES = new Set(['session.stale_revision', 'session.invalid_transition']);

/**
 * One booked session from the viewer's side: when it is on both clocks, who
 * teaches, the confirmations so far and what settling it does to the wallet.
 * Once it has ended, each member confirms it took place; the second
 * confirmation settles the credits.
 */
@Component({
  selector: 'cs-session-detail',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (notFound()) {
      <section aria-labelledby="session-missing">
        <h1 id="session-missing">Session not found</h1>
        <p>It does not exist or you are not one of its two members. <a routerLink="/exchanges">Back to your exchanges</a>.</p>
      </section>
    } @else if (item(); as found) {
      <section aria-labelledby="session-title">
        <p><a [routerLink]="['/exchanges', found.exchangeId]">Back to the exchange</a></p>
        <h1 id="session-title">Session with {{ view()?.other?.displayName }}</h1>
        <dl class="facts">
          <dt>Status</dt>
          <dd><span class="exchange-status" [attr.data-status]="found.status">{{ stageLabels[stage()] }}</span></dd>
          <dt>Your time ({{ view()?.me?.timeZoneId }})</dt>
          <dd>{{ range(view()?.me?.localStart ?? '', view()?.me?.localEnd ?? '') }}</dd>
          <dt>{{ view()?.other?.displayName }}'s time ({{ view()?.other?.timeZoneId }})</dt>
          <dd>{{ range(view()?.other?.localStart ?? '', view()?.other?.localEnd ?? '') }}</dd>
          <dt>UTC</dt>
          <dd>{{ range(found.start, found.end) }}</dd>
          <dt>Length</dt>
          <dd>{{ minutes(found.minutes) }} · {{ view()?.iTeach ? 'You teach' : view()?.other?.displayName + ' teaches' }}</dd>
        </dl>

        <p class="status" role="status" id="session-status" tabindex="-1">{{ notice() }}</p>
        @if (error(); as message) {
          <p class="form-error" role="alert">{{ message }}</p>
        }

        <h2>Credits</h2>
        <p data-testid="settlement">{{ settlement() }}</p>
        @if (found.status === 'scheduled') {
          <p data-testid="confirmations">{{ confirmations() }}</p>
        }
        @if (found.settlementJournal; as journal) {
          <p class="field-hint">
            Settled {{ when(journal.postedAt) }} in journal <code>{{ journal.journalId }}</code>.
            <a routerLink="/wallet">See your wallet</a>.
          </p>
        }

        @switch (stage()) {
          @case ('upcoming') {
            <p class="field-hint">
              You can confirm it took place once it ends. To call it off before it starts, cancel the exchange.
            </p>
          }
          @case ('confirm_now') {
            <div class="actions" role="group" aria-label="Next step">
              <button type="button" class="button" [disabled]="busy()" (click)="confirm()">Confirm it took place</button>
            </div>
          }
        }
      </section>
    } @else if (error(); as message) {
      <div class="form-error" role="alert">
        <p>{{ message }}</p>
        <button type="button" class="button-secondary" (click)="load()">Try again</button>
      </div>
    } @else {
      <p aria-live="polite">Loading the session…</p>
    }
  `,
})
export class SessionDetail implements OnChanges {
  private readonly api = inject(SessionsApi);
  private readonly session = inject(SessionService);

  readonly id = input.required<string>();
  /** `?booked=1` right after booking from the exchange page. */
  readonly booked = input<string>();

  protected readonly stageLabels = STAGE_LABELS;
  protected readonly minutes = formatMinutes;
  protected readonly range = wallClockRange;
  protected readonly when = (iso: string): string => formatInstant(iso);

  protected readonly item = signal<BookedSession | null>(null);
  protected readonly notFound = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly notice = signal('');
  protected readonly busy = signal(false);
  /** When the page last looked at the clock; refreshed on every load. */
  private readonly now = signal(new Date());

  private readonly meId = computed(() => this.session.me()?.id);
  protected readonly view = computed(() => {
    const found = this.item();
    return found ? sides(found, this.meId()) : null;
  });
  protected readonly stage = computed(() => {
    const found = this.item();
    return found ? sessionStage(found, this.now()) : 'upcoming';
  });
  protected readonly settlement = computed(() => {
    const found = this.item();
    return found ? settlementText(found, this.meId()) : '';
  });
  protected readonly confirmations = computed(() => {
    const found = this.item();
    return found ? confirmationText(found, this.meId()) : '';
  });

  ngOnChanges(): void {
    if (this.booked()) this.notice.set('Session booked. It is on both calendars now.');
    void this.load();
  }

  protected async confirm(): Promise<void> {
    const found = this.item();
    if (!found) return;
    this.busy.set(true);
    this.error.set(null);
    this.notice.set('');
    try {
      const updated = await this.api.confirmCompletion(found.id, found.revision);
      this.now.set(new Date());
      this.item.set(updated);
      this.notice.set(
        updated.settlement === 'settled'
          ? 'You both confirmed. The session is complete and the credits are settled.'
          : 'Thanks, your confirmation is recorded.',
      );
    } catch (error) {
      const problem = toApiError(error);
      this.error.set(sessionProblem(problem.code, problem.message));
      if (RELOAD_CODES.has(problem.code)) {
        await this.load(false);
      }
    } finally {
      this.busy.set(false);
      void focusWhenPresent(this.error() ? '.form-error' : '#session-status');
    }
  }

  protected async load(clearError = true): Promise<void> {
    if (clearError) this.error.set(null);
    this.notFound.set(false);
    try {
      const found = await this.api.get(this.id());
      this.now.set(new Date());
      this.item.set(found);
    } catch (error) {
      const problem = toApiError(error);
      if (problem.status === 404) {
        this.item.set(null);
        this.notFound.set(true);
      } else {
        this.error.set(problem.message);
      }
    }
  }
}
