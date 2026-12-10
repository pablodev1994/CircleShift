import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';

import type { ExchangeStatus, Participant } from '../exchanges/exchanges.api';

export const MESSAGE_MAX_LENGTH = 2000;

export interface Conversation {
  readonly id: string;
  readonly exchangeId: string;
  readonly exchangeStatus: ExchangeStatus;
  /** False once the exchange was cancelled: the history stays readable. */
  readonly acceptsMessages: boolean;
  readonly others: readonly Participant[];
  readonly lastSequence: number;
  readonly lastReadSequence: number;
  readonly unread: number;
  readonly createdAt: string;
  readonly lastMessageAt: string | null;
}

export interface ConversationPage {
  readonly items: readonly Conversation[];
  readonly total: number;
  readonly limit: number;
  readonly offset: number;
}

/** A stored message. `sequence` is 1, 2, 3… per conversation without gaps. */
export interface ChatMessage {
  readonly id: string;
  readonly conversationId: string;
  readonly sequence: number;
  readonly senderId: string;
  /** The delivery id the sender's device picked; retries reuse it. */
  readonly clientMessageId: string;
  readonly body: string;
  readonly createdAt: string;
}

export interface MessagePage {
  readonly items: readonly ChatMessage[];
  /** With `after`: newer messages follow. Otherwise: older messages precede the page. */
  readonly hasMore: boolean;
  readonly lastSequence: number;
}

export interface SentMessage {
  readonly message: ChatMessage;
  /** The server already had this delivery id: nothing new was stored. */
  readonly replayed: boolean;
}

export interface HistoryQuery {
  readonly after?: number;
  readonly before?: number;
  readonly limit?: number;
}

function params(values: object): HttpParams {
  let result = new HttpParams();
  for (const [key, value] of Object.entries(values)) {
    if (value !== undefined && value !== null) {
      result = result.set(key, String(value));
    }
  }
  return result;
}

/** `/api/v1/conversations`: the HTTP side of messaging (history, read position, sending without a live connection). */
@Injectable({ providedIn: 'root' })
export class ConversationsApi {
  private readonly http = inject(HttpClient);
  private readonly base = '/api/v1/conversations';

  list(limit = 20, offset = 0): Promise<ConversationPage> {
    return firstValueFrom(this.http.get<ConversationPage>(this.base, { params: params({ limit, offset }) }));
  }

  get(conversationId: string): Promise<Conversation> {
    return firstValueFrom(this.http.get<Conversation>(`${this.base}/${encodeURIComponent(conversationId)}`));
  }

  /** Opens (or returns) the conversation of an accepted exchange. */
  open(exchangeId: string): Promise<Conversation> {
    return firstValueFrom(this.http.post<Conversation>(this.base, { exchangeId }));
  }

  history(conversationId: string, query: HistoryQuery): Promise<MessagePage> {
    return firstValueFrom(
      this.http.get<MessagePage>(`${this.base}/${encodeURIComponent(conversationId)}/messages`, { params: params(query) }),
    );
  }

  send(conversationId: string, clientMessageId: string, body: string): Promise<SentMessage> {
    return firstValueFrom(
      this.http.post<SentMessage>(`${this.base}/${encodeURIComponent(conversationId)}/messages`, { clientMessageId, body }),
    );
  }

  markRead(conversationId: string, sequence: number): Promise<Conversation> {
    return firstValueFrom(this.http.put<Conversation>(`${this.base}/${encodeURIComponent(conversationId)}/read`, { sequence }));
  }
}
