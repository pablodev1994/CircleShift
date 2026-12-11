import { DestroyRef, Injectable, InjectionToken, inject, signal } from '@angular/core';
import type { HubConnection } from '@microsoft/signalr';
import { HubConnectionBuilder, HubConnectionState, LogLevel } from '@microsoft/signalr';
import { Subject } from 'rxjs';

import type { ChatMessage, Conversation, SentMessage } from './conversations.api';

export type LiveState = 'offline' | 'connecting' | 'live' | 'reconnecting';

/** Activity notice sent to every member's connections (inbox badges). */
export interface ConversationActivity {
  readonly conversationId: string;
  readonly lastSequence: number;
  readonly senderId: string;
  readonly at: string;
}

export const CONVERSATION_HUB_PATH = '/hubs/conversations';

/** Builds the hub connection; replaced by a fake in unit tests. */
export const HUB_CONNECTION_FACTORY = new InjectionToken<() => HubConnection>('HUB_CONNECTION_FACTORY', {
  providedIn: 'root',
  factory: () => () =>
    new HubConnectionBuilder()
      .withUrl(CONVERSATION_HUB_PATH, { withCredentials: true })
      // Keep trying after the default 0/2/10/30 s: 30 s apart until the page closes.
      .withAutomaticReconnect({ nextRetryDelayInMilliseconds: (retry) => [0, 2000, 10000][retry.previousRetryCount] ?? 30000 })
      .configureLogging(LogLevel.Warning)
      .build(),
});

/**
 * The page's SignalR connection to `/hubs/conversations`. The server checks
 * membership on every join and send; this service only tracks the connection
 * state and hands out what the server pushes. After a reconnect the server
 * has forgotten the joined groups, so listeners of {@link reconnected} join
 * again and catch up over HTTP.
 */
@Injectable()
export class ConversationHubClient {
  private readonly connection = inject(HUB_CONNECTION_FACTORY)();

  readonly state = signal<LiveState>('offline');
  readonly messages = new Subject<ChatMessage>();
  readonly activity = new Subject<ConversationActivity>();
  readonly reconnected = new Subject<void>();

  constructor() {
    this.connection.on('MessageCreated', (message: ChatMessage) => this.messages.next(message));
    this.connection.on('ConversationUpdated', (notice: ConversationActivity) => this.activity.next(notice));
    this.connection.onreconnecting(() => this.state.set('reconnecting'));
    this.connection.onreconnected(() => {
      this.state.set('live');
      this.reconnected.next();
    });
    this.connection.onclose(() => this.state.set('offline'));
    inject(DestroyRef).onDestroy(() => {
      this.messages.complete();
      this.activity.complete();
      this.reconnected.complete();
      void this.connection.stop();
    });
  }

  /** Starts the connection; false when the server can't be reached (the page keeps working over HTTP). */
  async start(): Promise<boolean> {
    if (this.connection.state !== HubConnectionState.Disconnected) {
      return this.connection.state === HubConnectionState.Connected;
    }
    this.state.set('connecting');
    try {
      await this.connection.start();
      this.state.set('live');
      return true;
    } catch {
      this.state.set('offline');
      return false;
    }
  }

  join(conversationId: string): Promise<Conversation> {
    return this.connection.invoke<Conversation>('JoinConversation', conversationId);
  }

  leave(conversationId: string): Promise<void> {
    return this.connection.invoke('LeaveConversation', conversationId);
  }

  send(conversationId: string, clientMessageId: string, body: string): Promise<SentMessage> {
    return this.connection.invoke<SentMessage>('SendMessage', conversationId, clientMessageId, body);
  }

  get connected(): boolean {
    return this.connection.state === HubConnectionState.Connected;
  }
}

/** Hub refusals read "<code>: <message>"; returns the code and the message. */
export function hubProblem(error: unknown): { readonly code: string; readonly message: string } {
  const text = error instanceof Error ? error.message : String(error);
  const match = /([a-z_]+\.[a-z_.]+): (.+)$/.exec(text);
  const [, code, message] = match ?? [];
  return code && message ? { code, message } : { code: 'network.unavailable', message: 'The live connection failed.' };
}
