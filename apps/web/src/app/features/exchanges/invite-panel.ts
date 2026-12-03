import { ChangeDetectionStrategy, Component, computed, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';

import { focusWhenPresent } from '../../core/a11y/focus';
import { toApiError } from '../../core/api/api-error';
import type { Exchange } from '../../core/exchanges/exchanges.api';
import { ExchangesApi } from '../../core/exchanges/exchanges.api';
import { EXCHANGE_LIMITS, exchangeProblem, formatInstant } from '../../core/exchanges/exchange-rules';
import type { Post } from '../../core/posts/posts.api';

/**
 * "Ask for a session" on someone else's published post: an optional message,
 * then the invitation. The author answers within 7 days; slot suggestions
 * come from both weekly availabilities once it exists.
 */
@Component({
  selector: 'cs-invite-panel',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @let item = post();
    @if (sent(); as exchange) {
      <p class="notice" role="status">
        Invitation sent to {{ item.author.displayName }}. They can answer until {{ when(exchange.expiresAt) }}.
        <a [routerLink]="['/exchanges', exchange.id]">See the invitation and suggested times</a>
      </p>
    } @else if (open()) {
      <form class="invite-panel" (submit)="$event.preventDefault(); send()" [attr.aria-label]="'Invite ' + item.author.displayName">
        <div class="field">
          <label [for]="'invite-message-' + item.id">Message to {{ item.author.displayName }} (optional)</label>
          <textarea
            [id]="'invite-message-' + item.id"
            rows="3"
            [maxLength]="limits.messageMax"
            [value]="message()"
            (input)="message.set(value($event))"
            [attr.aria-describedby]="'invite-hint-' + item.id"
          ></textarea>
          <p class="field-hint" [id]="'invite-hint-' + item.id">
            {{ remaining() }} characters left. Say what you hope to learn or share; don't include contact details.
          </p>
        </div>
        @if (error(); as message) {
          <p class="form-error" role="alert">
            {{ message }}
            @if (alreadyOpen()) {
              <a routerLink="/exchanges" [queryParams]="{ role: 'sent' }">Your sent exchanges</a>
            }
          </p>
        }
        <div class="actions">
          <button type="submit" class="button" [disabled]="busy()">{{ busy() ? 'Sending…' : 'Send invitation' }}</button>
          <button type="button" class="button-secondary" (click)="close()">Cancel</button>
        </div>
      </form>
    } @else {
      <button type="button" class="button-secondary" (click)="openPanel()">
        {{ item.kind === 'offer' ? 'Ask for a session' : 'Offer to help' }}<span class="visually-hidden">: {{ item.title }}</span>
      </button>
    }
  `,
})
export class InvitePanel {
  private readonly api = inject(ExchangesApi);

  readonly post = input.required<Post>();

  protected readonly limits = EXCHANGE_LIMITS;
  protected readonly when = (iso: string): string => formatInstant(iso);

  protected readonly open = signal(false);
  protected readonly message = signal('');
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly alreadyOpen = signal(false);
  protected readonly sent = signal<Exchange | null>(null);
  protected readonly remaining = computed(() => EXCHANGE_LIMITS.messageMax - this.message().length);

  protected value(event: Event): string {
    return (event.target as HTMLTextAreaElement).value;
  }

  protected openPanel(): void {
    this.open.set(true);
    void focusWhenPresent(`#invite-message-${this.post().id}`);
  }

  protected close(): void {
    this.open.set(false);
    this.error.set(null);
    this.alreadyOpen.set(false);
  }

  protected async send(): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    this.alreadyOpen.set(false);
    try {
      this.sent.set(await this.api.invite(this.post().id, this.message().trim() || null));
    } catch (error) {
      const problem = toApiError(error);
      this.alreadyOpen.set(problem.code === 'exchange.already_open');
      this.error.set(exchangeProblem(problem.code, problem.message));
    } finally {
      this.busy.set(false);
    }
  }
}
