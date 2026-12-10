import type { OnChanges } from '@angular/core';
import { ChangeDetectionStrategy, Component, computed, inject, input, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';

import { focusWhenPresent } from '../../core/a11y/focus';
import { toApiError } from '../../core/api/api-error';
import { SessionService } from '../../core/auth/session.service';
import type { Exchange, ExchangeEvent, Slot, SlotSuggestions } from '../../core/exchanges/exchanges.api';
import { ExchangesApi } from '../../core/exchanges/exchanges.api';
import {
  EXCHANGE_LIMITS,
  STATUS_LABELS,
  actionsFor,
  counterpart,
  exchangeProblem,
  formatInstant,
  providerLabel,
  wallClockRange,
} from '../../core/exchanges/exchange-rules';
import { ConversationsApi } from '../../core/messaging/conversations.api';
import { messageProblem } from '../../core/messaging/thread';
import { formatMinutes } from '../../core/posts/post-rules';
import type { BookedSession } from '../../core/wallet/wallet.api';
import { SessionsApi } from '../../core/wallet/wallet.api';
import { STAGE_LABELS, sessionProblem, sessionStage } from '../../core/wallet/wallet-rules';

type Step = 'decline' | 'withdraw' | 'cancel';

/** Codes after which the page reloads the exchange, because it moved on. */
const RELOAD_CODES = new Set([
  'exchange.stale_version',
  'exchange.expired',
  'exchange.invalid_transition',
  'exchange.unavailable',
  'session.outside_availability',
  'session.conflict',
]);

const STEP_TEXT: Readonly<Record<Step, { readonly button: string; readonly question: string; readonly done: string }>> = {
  decline: { button: 'Decline', question: 'Decline this invitation?', done: 'You declined the invitation.' },
  withdraw: { button: 'Withdraw', question: 'Withdraw your invitation?', done: 'You withdrew the invitation.' },
  cancel: { button: 'Cancel exchange', question: 'Call off this exchange?', done: 'The exchange is cancelled.' },
};

/**
 * One exchange from the viewer's side: what was asked, the next step they can
 * take, slot suggestions in both participants' local time, and the history.
 */
@Component({
  selector: 'cs-exchange-detail',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (notFound()) {
      <section aria-labelledby="exchange-missing">
        <h1 id="exchange-missing">Exchange not found</h1>
        <p>It does not exist or you are not one of its two members. <a routerLink="/exchanges">Back to your exchanges</a>.</p>
      </section>
    } @else if (exchange(); as item) {
      <section aria-labelledby="exchange-title">
        <p><a routerLink="/exchanges" [queryParams]="{ role: isRequester() ? 'sent' : 'received' }">Back to your exchanges</a></p>
        <h1 id="exchange-title">{{ item.post.title }}</h1>
        <dl class="facts">
          <dt>Status</dt>
          <dd><span class="exchange-status" [attr.data-status]="item.status">{{ statusLabels[item.status] }}</span></dd>
          <dt>{{ isRequester() ? 'Invited' : 'Invited by' }}</dt>
          <dd><a [routerLink]="['/members', other().id]">{{ other().displayName }}</a></dd>
          <dt>Session</dt>
          <dd>{{ minutes(item.sessionMinutes) }} · {{ provider() }}</dd>
          <dt>Sent</dt>
          <dd>{{ when(item.createdAt) }}</dd>
          @if (item.status === 'proposed') {
            <dt>Answer by</dt>
            <dd>{{ when(item.expiresAt) }}</dd>
          }
        </dl>
        @if (item.message) {
          <h2>Message</h2>
          <p class="bio">{{ item.message }}</p>
        }

        <p class="status" role="status" id="exchange-status" tabindex="-1">{{ notice() }}</p>
        @if (error(); as message) {
          <p class="form-error" role="alert">{{ message }}</p>
        }

        @if (confirming(); as step) {
          <form class="block-panel" (submit)="$event.preventDefault(); run(step)" [attr.aria-label]="stepText[step].question">
            <p><strong>{{ stepText[step].question }}</strong></p>
            <div class="field">
              <label for="exchange-reason">Reason (optional, the other member sees it)</label>
              <input id="exchange-reason" [maxLength]="limits.reasonMax" [value]="reason()" (input)="reason.set(value($event))" />
            </div>
            <div class="actions">
              <button type="submit" class="button-danger" [disabled]="busy()">{{ stepText[step].button }}</button>
              <button type="button" class="button-secondary" (click)="closeConfirm()" (keydown.escape)="closeConfirm()">Keep it</button>
            </div>
          </form>
        } @else if (hasActions()) {
          <div class="actions" role="group" aria-label="Next step">
            @if (actions().accept) {
              <button type="button" class="button" [disabled]="busy()" (click)="accept()">Accept</button>
            }
            @if (actions().decline) {
              <button type="button" class="button-secondary" [disabled]="busy()" (click)="confirm('decline')">Decline…</button>
            }
            @if (actions().withdraw) {
              <button type="button" class="button-secondary" [disabled]="busy()" (click)="confirm('withdraw')">Withdraw…</button>
            }
            @if (actions().cancel) {
              <button type="button" class="button-secondary" [disabled]="busy()" (click)="confirm('cancel')">Cancel exchange…</button>
            }
          </div>
        }

        @if (canMessage()) {
          <p>
            <button type="button" class="button-secondary" [disabled]="busy()" (click)="openConversation()">Message {{ other().displayName }}</button>
          </p>
        }

        @if (booked(); as found) {
          <h2>Booked session</h2>
          <p>
            <a [routerLink]="['/sessions', found.id]">{{ range(ownSide(found)[0], ownSide(found)[1]) }}</a>
            · <span class="exchange-status" [attr.data-status]="found.status">{{ stageLabels[stage(found)] }}</span>
          </p>
        }

        @if (item.status === 'proposed' || item.status === 'accepted') {
          <h2 id="slots-title">Suggested times</h2>
          @if (slotsError(); as message) {
            <p class="form-error" role="alert">{{ message }}</p>
          } @else if (suggestions(); as found) {
            <p class="field-hint">
              Times when both weekly availabilities overlap in the next two weeks, at least 12 hours ahead.
              @if (item.status === 'accepted') {
                Agree on one of them together, then either of you books it. Booking holds the learner's credits until you
                both confirm the session took place.
              } @else {
                Nothing can be booked until the invitation is accepted.
              }
            </p>
            @if (!mine()?.hasAvailability) {
              <p class="notice">
                You have no weekly availability yet. <a routerLink="/availability">Add your availability</a> to get suggestions.
              </p>
            }
            @if (!theirs()?.hasAvailability) {
              <p class="notice">{{ other().displayName }} has not added a weekly availability yet.</p>
            }
            @if (found.slots.length === 0) {
              <p>No shared times in this period.</p>
            } @else {
              <div class="table-scroll" tabindex="0" role="region" aria-labelledby="slots-title">
                <table class="slots">
                  <thead>
                    <tr>
                      <th scope="col">Your time ({{ mine()?.timeZoneId }})</th>
                      <th scope="col">{{ other().displayName }}'s time ({{ theirs()?.timeZoneId }})</th>
                      <th scope="col">UTC</th>
                      @if (item.status === 'accepted') {
                        <th scope="col"><span class="visually-hidden">Book</span></th>
                      }
                    </tr>
                  </thead>
                  <tbody>
                    @for (slot of found.slots; track slot.start) {
                      <tr>
                        <td>
                          {{ ownRange(slot) }}
                          @if (slot.clockChange) {
                            <span class="clock-change">Clock change nearby: check this time</span>
                          }
                        </td>
                        <td>{{ theirRange(slot) }}</td>
                        <td>{{ range(slot.start, slot.end) }}</td>
                        @if (item.status === 'accepted') {
                          <td>
                            <button
                              type="button"
                              class="button-secondary"
                              [disabled]="busy()"
                              [attr.aria-label]="'Book ' + ownRange(slot)"
                              (click)="book(slot)"
                            >
                              Book
                            </button>
                          </td>
                        }
                      </tr>
                    }
                  </tbody>
                </table>
              </div>
            }
          } @else {
            <p aria-live="polite">Looking for shared times…</p>
          }
        }

        <h2>History</h2>
        <ol class="history">
          @for (event of events(); track event.version) {
            <li>
              {{ when(event.occurredAt) }}: {{ describe(event) }}
              @if (event.reason) {
                <span class="field-hint"> “{{ event.reason }}”</span>
              }
            </li>
          }
        </ol>
      </section>
    } @else if (error(); as message) {
      <div class="form-error" role="alert">
        <p>{{ message }}</p>
        <button type="button" class="button-secondary" (click)="load()">Try again</button>
      </div>
    } @else {
      <p aria-live="polite">Loading the exchange…</p>
    }
  `,
})
export class ExchangeDetail implements OnChanges {
  private readonly api = inject(ExchangesApi);
  private readonly sessions = inject(SessionsApi);
  private readonly conversations = inject(ConversationsApi);
  private readonly session = inject(SessionService);
  private readonly router = inject(Router);

  readonly id = input.required<string>();

  protected readonly statusLabels = STATUS_LABELS;
  protected readonly stepText = STEP_TEXT;
  protected readonly limits = EXCHANGE_LIMITS;
  protected readonly minutes = formatMinutes;
  protected readonly range = wallClockRange;
  protected readonly when = (iso: string): string => formatInstant(iso);
  protected readonly stageLabels = STAGE_LABELS;
  protected readonly stage = (found: BookedSession) => sessionStage(found, new Date());

  protected readonly exchange = signal<Exchange | null>(null);
  protected readonly events = signal<readonly ExchangeEvent[]>([]);
  protected readonly suggestions = signal<SlotSuggestions | null>(null);
  protected readonly booked = signal<BookedSession | null>(null);
  protected readonly slotsError = signal<string | null>(null);
  protected readonly notFound = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly notice = signal('');
  protected readonly busy = signal(false);
  protected readonly confirming = signal<Step | null>(null);
  protected readonly reason = signal('');

  private readonly meId = computed(() => this.session.me()?.id);
  protected readonly isRequester = computed(() => this.exchange()?.requester.id === this.meId());
  protected readonly other = computed(() => {
    const item = this.exchange();
    return item ? counterpart(item, this.meId()) : { id: '', displayName: '' };
  });
  protected readonly provider = computed(() => {
    const item = this.exchange();
    return item ? providerLabel(item, this.meId()) : '';
  });
  protected readonly actions = computed(() => {
    const item = this.exchange();
    return item ? actionsFor(item, this.meId()) : { accept: false, decline: false, withdraw: false, cancel: false };
  });
  protected readonly hasActions = computed(() => Object.values(this.actions()).some(Boolean));
  /** The private conversation opens once the invitation is accepted. */
  protected readonly canMessage = computed(() => {
    const status = this.exchange()?.status;
    return status === 'accepted' || status === 'scheduled' || status === 'completed';
  });
  protected readonly mine = computed(() => {
    const found = this.suggestions();
    return found ? (this.isRequester() ? found.requester : found.recipient) : null;
  });
  protected readonly theirs = computed(() => {
    const found = this.suggestions();
    return found ? (this.isRequester() ? found.recipient : found.requester) : null;
  });

  ngOnChanges(): void {
    void this.load();
  }

  protected value(event: Event): string {
    return (event.target as HTMLInputElement).value;
  }

  protected ownRange(slot: Slot): string {
    return this.isRequester() ? wallClockRange(slot.requesterStart, slot.requesterEnd) : wallClockRange(slot.recipientStart, slot.recipientEnd);
  }

  protected theirRange(slot: Slot): string {
    return this.isRequester() ? wallClockRange(slot.recipientStart, slot.recipientEnd) : wallClockRange(slot.requesterStart, slot.requesterEnd);
  }

  protected describe(event: ExchangeEvent): string {
    const item = this.exchange();
    const actor =
      event.actorId === null
        ? null
        : event.actorId === this.meId()
          ? 'You'
          : event.actorId === item?.requester.id
            ? item.requester.displayName
            : (item?.recipient.displayName ?? 'Someone');
    switch (event.toStatus) {
      case 'proposed':
        return `${actor ?? 'Someone'} sent the invitation`;
      case 'accepted':
        return `${actor ?? 'Someone'} accepted`;
      case 'declined':
        return `${actor ?? 'Someone'} declined`;
      case 'cancelled':
        return event.fromStatus === 'proposed' ? `${actor ?? 'Someone'} withdrew the invitation` : `${actor ?? 'Someone'} cancelled`;
      case 'expired':
        return 'The invitation expired without an answer';
      case 'scheduled':
        return `${actor ?? 'Someone'} booked the session`;
      case 'completed':
        return `${actor ?? 'Someone'} confirmed last; the session is complete and the credits are settled`;
    }
  }

  protected ownSide(found: BookedSession): [string, string] {
    const me = found.provider.id === this.meId() ? found.provider : found.learner;
    return [me.localStart, me.localEnd];
  }

  /** Opens (or finds) this exchange's conversation and goes there. */
  protected async openConversation(): Promise<void> {
    const item = this.exchange();
    if (!item) {
      return;
    }
    this.busy.set(true);
    this.error.set(null);
    try {
      const conversation = await this.conversations.open(item.id);
      await this.router.navigate(['/conversations', conversation.id]);
    } catch (error) {
      const problem = toApiError(error);
      this.error.set(messageProblem(problem.code, problem.message));
    } finally {
      this.busy.set(false);
    }
  }

  /** Books the slot for this accepted exchange, then opens the session. */
  protected async book(slot: Slot): Promise<void> {
    const item = this.exchange();
    if (!item) return;
    this.busy.set(true);
    this.error.set(null);
    this.notice.set('');
    try {
      const created = await this.sessions.schedule(item.id, item.version, slot.start);
      await this.router.navigate(['/sessions', created.id], { queryParams: { booked: 1 } });
    } catch (error) {
      const problem = toApiError(error);
      const own = problem.code.startsWith('session.') || problem.code.startsWith('credits.');
      this.error.set(own ? sessionProblem(problem.code, problem.message) : exchangeProblem(problem.code, problem.message));
      if (RELOAD_CODES.has(problem.code)) {
        await this.load(false);
      }
      void focusWhenPresent('.form-error');
    } finally {
      this.busy.set(false);
    }
  }

  protected confirm(step: Step): void {
    this.reason.set('');
    this.error.set(null);
    this.confirming.set(step);
    void focusWhenPresent('#exchange-reason');
  }

  protected closeConfirm(): void {
    this.confirming.set(null);
    void focusWhenPresent('[aria-label="Next step"] button');
  }

  protected async accept(): Promise<void> {
    const item = this.exchange();
    if (!item) return;
    await this.change(() => this.api.accept(item.id, item.version), 'You accepted. Pick one of the suggested times together.');
  }

  protected async run(step: Step): Promise<void> {
    const item = this.exchange();
    if (!item) return;
    const reason = this.reason().trim() || null;
    await this.change(
      () => (step === 'decline' ? this.api.decline(item.id, item.version, reason) : this.api.cancel(item.id, item.version, reason)),
      STEP_TEXT[step].done,
    );
  }

  private async change(action: () => Promise<Exchange>, done: string): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    this.notice.set('');
    try {
      const updated = await action();
      this.confirming.set(null);
      this.exchange.set(updated);
      this.notice.set(done);
      await Promise.all([this.loadEvents(updated.id), this.loadSlots(updated), this.loadBooked(updated)]);
    } catch (error) {
      const problem = toApiError(error);
      this.error.set(exchangeProblem(problem.code, problem.message));
      this.confirming.set(null);
      if (RELOAD_CODES.has(problem.code)) {
        await this.load(false);
      }
    } finally {
      this.busy.set(false);
      void focusWhenPresent(this.error() ? '.form-error' : '#exchange-status');
    }
  }

  protected async load(clearError = true): Promise<void> {
    if (clearError) this.error.set(null);
    this.notFound.set(false);
    try {
      const item = await this.api.get(this.id());
      this.exchange.set(item);
      await Promise.all([this.loadEvents(item.id), this.loadSlots(item), this.loadBooked(item)]);
    } catch (error) {
      const problem = toApiError(error);
      if (problem.status === 404) {
        this.exchange.set(null);
        this.notFound.set(true);
      } else {
        this.error.set(problem.message);
      }
    }
  }

  private async loadEvents(exchangeId: string): Promise<void> {
    try {
      this.events.set(await this.api.events(exchangeId));
    } catch {
      this.events.set([]);
    }
  }

  /** The session of a booked or completed exchange. */
  private async loadBooked(item: Exchange): Promise<void> {
    if (item.status !== 'scheduled' && item.status !== 'completed') {
      this.booked.set(null);
      return;
    }
    try {
      const page = await this.sessions.list({ exchangeId: item.id, limit: 5 });
      this.booked.set(page.items.find((found) => found.status !== 'cancelled') ?? null);
    } catch {
      this.booked.set(null);
    }
  }

  private async loadSlots(item: Exchange): Promise<void> {
    this.slotsError.set(null);
    if (item.status !== 'proposed' && item.status !== 'accepted') {
      this.suggestions.set(null);
      return;
    }
    try {
      this.suggestions.set(await this.api.slotSuggestions(item.id));
    } catch (error) {
      this.suggestions.set(null);
      this.slotsError.set(toApiError(error).message);
    }
  }
}
