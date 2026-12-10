import type { OnInit } from '@angular/core';
import { ChangeDetectionStrategy, Component, DestroyRef, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';

import { toApiError } from '../../core/api/api-error';
import { STATUS_LABELS, formatInstant } from '../../core/exchanges/exchange-rules';
import { ConversationHubClient } from '../../core/messaging/conversation-hub';
import type { Conversation } from '../../core/messaging/conversations.api';
import { ConversationsApi } from '../../core/messaging/conversations.api';

/** The member's conversations, newest activity first, with unread counts that update live. */
@Component({
  selector: 'cs-conversation-list',
  imports: [RouterLink],
  providers: [ConversationHubClient],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section aria-labelledby="conversations-title">
      <h1 id="conversations-title">Messages</h1>
      <p class="field-hint">One private conversation per accepted exchange. Open one from its exchange page.</p>
      @if (error(); as message) {
        <div class="form-error" role="alert">
          <p>{{ message }}</p>
          <button type="button" class="button-secondary" (click)="load()">Try again</button>
        </div>
      } @else if (conversations(); as items) {
        @if (items.length === 0) {
          <p>No conversations yet. <a routerLink="/exchanges">Go to your exchanges</a>.</p>
        } @else {
          <ul class="plain-list conversation-list">
            @for (item of items; track item.id) {
              <li>
                <a [routerLink]="['/conversations', item.id]">{{ names(item) }}</a>
                <span class="exchange-status" [attr.data-status]="item.exchangeStatus">{{ statusLabels[item.exchangeStatus] }}</span>
                @if (item.unread > 0) {
                  <span class="unread">{{ item.unread }} unread</span>
                }
                <span class="field-hint">{{ item.lastMessageAt ? 'Last message ' + when(item.lastMessageAt) : 'No messages yet' }}</span>
              </li>
            }
          </ul>
        }
      } @else {
        <p aria-live="polite">Loading your conversations…</p>
      }
    </section>
  `,
})
export class ConversationList implements OnInit {
  private readonly api = inject(ConversationsApi);
  private readonly hub = inject(ConversationHubClient);

  protected readonly statusLabels = STATUS_LABELS;
  protected readonly when = (iso: string): string => formatInstant(iso);
  protected readonly conversations = signal<readonly Conversation[] | null>(null);
  protected readonly error = signal<string | null>(null);

  constructor() {
    const destroyRef = inject(DestroyRef);
    // Any activity (or a reconnect after missing some) reloads the list.
    this.hub.activity.pipe(takeUntilDestroyed(destroyRef)).subscribe(() => void this.load());
    this.hub.reconnected.pipe(takeUntilDestroyed(destroyRef)).subscribe(() => void this.load());
  }

  ngOnInit(): void {
    void this.load();
    void this.hub.start();
  }

  protected names(item: Conversation): string {
    return item.others.map((other) => other.displayName).join(', ');
  }

  async load(): Promise<void> {
    try {
      this.conversations.set((await this.api.list(50)).items);
      this.error.set(null);
    } catch (error) {
      this.error.set(toApiError(error).message);
    }
  }
}
