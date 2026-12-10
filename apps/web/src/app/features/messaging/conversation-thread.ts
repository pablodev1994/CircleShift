import type { OnChanges, OnDestroy } from '@angular/core';
import { ChangeDetectionStrategy, Component, DestroyRef, computed, inject, input, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';

import { toApiError } from '../../core/api/api-error';
import { SessionService } from '../../core/auth/session.service';
import { STATUS_LABELS, formatInstant } from '../../core/exchanges/exchange-rules';
import type { LiveState } from '../../core/messaging/conversation-hub';
import { ConversationHubClient, hubProblem } from '../../core/messaging/conversation-hub';
import type { ChatMessage, Conversation, SentMessage } from '../../core/messaging/conversations.api';
import { ConversationsApi, MESSAGE_MAX_LENGTH } from '../../core/messaging/conversations.api';
import type { ThreadEntry } from '../../core/messaging/thread';
import {
  contiguousSequence,
  draftProblem,
  firstConfirmedSequence,
  lastConfirmedSequence,
  leavesGap,
  markPending,
  mergeMessages,
  messageProblem,
  withPending,
  withoutPending,
} from '../../core/messaging/thread';

const PAGE_SIZE = 50;

/** Refusals after which retrying the same message can't help. */
const FINAL_CODES = new Set(['conversation.closed', 'conversation.unavailable', 'conversation.not_found', 'message.body_invalid', 'message.delivery_id_reused']);

const LIVE_TEXT: Readonly<Record<LiveState, string>> = {
  live: 'Live: new messages appear as they arrive.',
  connecting: 'Connecting…',
  reconnecting: 'Connection lost. Reconnecting… Messages you send are kept and sent once you are back.',
  offline: 'Not connected live. Messages still send; reload or use “Check for new messages” to see replies.',
};

/**
 * The private thread of one exchange. History comes from the API by sequence
 * number; new messages arrive over SignalR. Messages typed here show as
 * “Sending…” until the server confirms them, keep their delivery id on retry
 * (so nothing posts twice), and every reconnect joins again and loads what
 * was missed.
 */
@Component({
  selector: 'cs-conversation-thread',
  imports: [RouterLink],
  providers: [ConversationHubClient],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (notFound()) {
      <section aria-labelledby="conversation-missing">
        <h1 id="conversation-missing">Conversation not found</h1>
        <p>It does not exist or you are not one of its members. <a routerLink="/conversations">Back to your messages</a>.</p>
      </section>
    } @else if (conversation(); as item) {
      <section aria-labelledby="conversation-title" class="thread-page">
        <p><a routerLink="/conversations">Back to your messages</a> · <a [routerLink]="['/exchanges', item.exchangeId]">Exchange</a></p>
        <h1 id="conversation-title">Conversation with {{ names() }}</h1>
        <p>
          <span class="exchange-status" [attr.data-status]="item.exchangeStatus">{{ statusLabels[item.exchangeStatus] }}</span>
          <span class="live-state" [attr.data-state]="hub.state()" role="status">{{ liveText[hub.state()] }}</span>
        </p>

        @if (hasOlder()) {
          <button type="button" class="button-secondary" [disabled]="loadingOlder()" (click)="loadOlder()">Show earlier messages</button>
        }

        @if (entries().length === 0) {
          <p class="field-hint">No messages yet. Say hello and agree on a time.</p>
        }
        <ol class="thread" role="log" aria-live="polite" aria-label="Messages">
          @for (entry of entries(); track key(entry)) {
            @if (entry.kind === 'confirmed') {
              <li class="thread-message" [class.thread-mine]="entry.message.senderId === meId()" [attr.data-sequence]="entry.message.sequence">
                <span class="thread-meta">{{ senderName(entry.message) }} · <time [attr.datetime]="entry.message.createdAt">{{ when(entry.message.createdAt) }}</time></span>
                <p class="thread-body">{{ entry.message.body }}</p>
              </li>
            } @else {
              <li class="thread-message thread-mine thread-pending" [attr.data-state]="entry.state">
                <span class="thread-meta">You · {{ entry.state === 'sending' ? 'Sending…' : 'Not sent' }}</span>
                <p class="thread-body">{{ entry.body }}</p>
                @if (entry.state === 'failed') {
                  <p class="form-error">{{ entry.error }}</p>
                  <div class="actions">
                    @if (entry.error !== null && retryable(entry.clientMessageId)) {
                      <button type="button" class="button-secondary" (click)="retry(entry.clientMessageId)">Retry</button>
                    }
                    <button type="button" class="link-button" (click)="discard(entry.clientMessageId)">Discard</button>
                  </div>
                }
              </li>
            }
          }
        </ol>

        @if (error(); as message) {
          <p class="form-error" role="alert">{{ message }}</p>
        }
        @if (hub.state() !== 'live') {
          <button type="button" class="button-secondary" [disabled]="catchingUp()" (click)="catchUp()">Check for new messages</button>
        }

        @if (item.acceptsMessages) {
          <form class="composer" (submit)="$event.preventDefault(); submit()" aria-label="Write a message">
            <div class="field">
              <label for="message-body">Message</label>
              <textarea
                id="message-body"
                rows="3"
                [maxLength]="maxLength"
                [value]="draft()"
                (input)="draft.set(value($event))"
                (keydown.control.enter)="submit()"
                [attr.aria-describedby]="draftError() ? 'message-error' : 'message-hint'"
              ></textarea>
              <p class="field-hint" id="message-hint">{{ draft().length }} / {{ maxLength }} · Ctrl+Enter sends</p>
              @if (draftError(); as message) {
                <p class="field-error" id="message-error" role="alert">{{ message }}</p>
              }
            </div>
            <button type="submit" class="button">Send</button>
          </form>
        } @else {
          <p class="notice">This exchange is {{ statusLabels[item.exchangeStatus].toLowerCase() }}, so the conversation is read-only.</p>
        }
      </section>
    } @else if (error(); as message) {
      <div class="form-error" role="alert">
        <p>{{ message }}</p>
        <button type="button" class="button-secondary" (click)="load()">Try again</button>
      </div>
    } @else {
      <p aria-live="polite">Loading the conversation…</p>
    }
  `,
})
export class ConversationThread implements OnChanges, OnDestroy {
  private readonly api = inject(ConversationsApi);
  private readonly session = inject(SessionService);
  protected readonly hub = inject(ConversationHubClient);

  readonly id = input.required<string>();

  protected readonly statusLabels = STATUS_LABELS;
  protected readonly liveText = LIVE_TEXT;
  protected readonly maxLength = MESSAGE_MAX_LENGTH;
  protected readonly when = (iso: string): string => formatInstant(iso);

  protected readonly conversation = signal<Conversation | null>(null);
  protected readonly entries = signal<readonly ThreadEntry[]>([]);
  protected readonly hasOlder = signal(false);
  protected readonly loadingOlder = signal(false);
  protected readonly catchingUp = signal(false);
  protected readonly notFound = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly draft = signal('');
  protected readonly draftError = signal<string | null>(null);

  protected readonly meId = computed(() => this.session.me()?.id);
  protected readonly names = computed(() =>
    (this.conversation()?.others ?? []).map((other) => other.displayName).join(', '),
  );

  /** Pending sends whose refusal is final (no Retry button). */
  private readonly finalFailures = new Set<string>();
  private reportedRead = 0;
  private joined: string | null = null;
  private catchUpRunning: Promise<void> | null = null;

  constructor() {
    this.hub.messages.pipe(takeUntilDestroyed(inject(DestroyRef))).subscribe((message) => this.receive(message));
    this.hub.reconnected.pipe(takeUntilDestroyed(inject(DestroyRef))).subscribe(() => void this.rejoin());
  }

  ngOnChanges(): void {
    void this.load();
  }

  ngOnDestroy(): void {
    if (this.joined && this.hub.connected) {
      void this.hub.leave(this.joined).catch(() => undefined);
    }
  }

  protected value(event: Event): string {
    return (event.target as HTMLTextAreaElement).value;
  }

  protected key(entry: ThreadEntry): string {
    return entry.kind === 'confirmed' ? `m:${entry.message.id}` : `p:${entry.clientMessageId}`;
  }

  protected senderName(message: ChatMessage): string {
    if (message.senderId === this.meId()) {
      return 'You';
    }
    return this.conversation()?.others.find((other) => other.id === message.senderId)?.displayName ?? 'Member';
  }

  protected retryable(clientMessageId: string): boolean {
    return !this.finalFailures.has(clientMessageId);
  }

  async load(): Promise<void> {
    const id = this.id();
    this.error.set(null);
    this.notFound.set(false);
    try {
      const [conversation, page] = await Promise.all([this.api.get(id), this.api.history(id, { limit: PAGE_SIZE })]);
      this.conversation.set(conversation);
      this.entries.set(mergeMessages([], page.items, this.meId()));
      this.hasOlder.set(page.hasMore);
      this.reportedRead = conversation.lastReadSequence;
      void this.markRead();
      void this.connect(id);
    } catch (error) {
      const problem = toApiError(error);
      if (problem.status === 404) {
        this.notFound.set(true);
      } else {
        this.error.set(messageProblem(problem.code, problem.message));
      }
    }
  }

  protected async loadOlder(): Promise<void> {
    const before = firstConfirmedSequence(this.entries());
    if (before === null) {
      return;
    }
    this.loadingOlder.set(true);
    try {
      const page = await this.api.history(this.id(), { before, limit: PAGE_SIZE });
      this.entries.update((entries) => mergeMessages(entries, page.items, this.meId()));
      this.hasOlder.set(page.hasMore);
    } catch (error) {
      const problem = toApiError(error);
      this.error.set(messageProblem(problem.code, problem.message));
    } finally {
      this.loadingOlder.set(false);
    }
  }

  /** Loads every message after the newest one shown (after a reconnect or a lost notice). */
  async catchUp(): Promise<void> {
    // One catch-up at a time; a second request waits for the running one and then runs again.
    while (this.catchUpRunning) {
      await this.catchUpRunning;
    }
    this.catchUpRunning = this.runCatchUp();
    try {
      await this.catchUpRunning;
    } finally {
      this.catchUpRunning = null;
    }
  }

  protected async submit(): Promise<void> {
    const body = this.draft();
    const problem = draftProblem(body);
    this.draftError.set(problem);
    if (problem) {
      return;
    }
    const clientMessageId = crypto.randomUUID();
    this.entries.update((entries) => withPending(entries, clientMessageId, body.trim()));
    this.draft.set('');
    await this.deliver(clientMessageId, body.trim());
  }

  protected async retry(clientMessageId: string): Promise<void> {
    const entry = this.entries().find((candidate) => candidate.kind === 'pending' && candidate.clientMessageId === clientMessageId);
    if (entry?.kind !== 'pending') {
      return;
    }
    this.entries.update((entries) => markPending(entries, clientMessageId, 'sending'));
    await this.deliver(clientMessageId, entry.body);
  }

  protected discard(clientMessageId: string): void {
    this.finalFailures.delete(clientMessageId);
    this.entries.update((entries) => withoutPending(entries, clientMessageId));
  }

  /** Sends over the live connection when there is one, else over HTTP; the delivery id stays the same on every try. */
  private async deliver(clientMessageId: string, body: string): Promise<void> {
    const id = this.id();
    let sent: SentMessage;
    try {
      sent = this.hub.connected ? await this.hub.send(id, clientMessageId, body) : await this.api.send(id, clientMessageId, body);
    } catch (error) {
      const problem = error instanceof Error && !('status' in error) ? hubProblem(error) : toApiError(error);
      if (FINAL_CODES.has(problem.code)) {
        this.finalFailures.add(clientMessageId);
      }
      this.entries.update((entries) => markPending(entries, clientMessageId, 'failed', messageProblem(problem.code, problem.message)));
      if (problem.code === 'conversation.closed') {
        void this.refreshConversation();
      }
      return;
    }
    this.receive(sent.message);
  }

  private receive(message: ChatMessage): void {
    if (message.conversationId !== this.id()) {
      return;
    }
    const gap = leavesGap(this.entries(), message);
    this.entries.update((entries) => mergeMessages(entries, [message], this.meId()));
    if (gap) {
      void this.catchUp();
    }
    void this.markRead();
  }

  private async connect(conversationId: string): Promise<void> {
    if (await this.hub.start()) {
      await this.rejoin(conversationId);
    }
  }

  /** Groups don't survive a reconnect: join again, then load what arrived meanwhile. */
  private async rejoin(conversationId = this.id()): Promise<void> {
    try {
      const fresh = await this.hub.join(conversationId);
      this.joined = conversationId;
      this.conversation.set(fresh);
      if (fresh.lastSequence > lastConfirmedSequence(this.entries())) {
        await this.catchUp();
      }
    } catch (error) {
      const problem = hubProblem(error);
      this.error.set(messageProblem(problem.code, problem.message));
    }
  }

  private async runCatchUp(): Promise<void> {
    this.catchingUp.set(true);
    try {
      for (;;) {
        const page = await this.api.history(this.id(), { after: contiguousSequence(this.entries()), limit: PAGE_SIZE });
        this.entries.update((entries) => mergeMessages(entries, page.items, this.meId()));
        if (!page.hasMore || page.items.length === 0) {
          break;
        }
      }
      this.error.set(null);
      void this.markRead();
    } catch (error) {
      const problem = toApiError(error);
      this.error.set(messageProblem(problem.code, problem.message));
    } finally {
      this.catchingUp.set(false);
    }
  }

  private async refreshConversation(): Promise<void> {
    try {
      this.conversation.set(await this.api.get(this.id()));
    } catch {
      // The thread stays as it is; the refusal message already explains.
    }
  }

  /** Reports the newest message shown as read (forward only; the server keeps the furthest position). */
  private async markRead(): Promise<void> {
    const last = lastConfirmedSequence(this.entries());
    if (last <= this.reportedRead) {
      return;
    }
    this.reportedRead = last;
    try {
      await this.api.markRead(this.id(), last);
    } catch {
      this.reportedRead = 0;
    }
  }
}
