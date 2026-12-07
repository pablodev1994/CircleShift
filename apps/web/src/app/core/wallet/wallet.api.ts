import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';

export const SESSION_STATUSES = ['scheduled', 'completed', 'cancelled'] as const;
export const SETTLEMENT_STATES = ['awaiting_confirmations', 'settled', 'not_settled'] as const;

export type SessionStatus = (typeof SESSION_STATUSES)[number];
export type SettlementState = (typeof SETTLEMENT_STATES)[number];
export type JournalKind = 'bootstrap_grant' | 'session_settlement';
export type PostingType = 'issue' | 'grant' | 'spend' | 'earn';

/** A participant with the session's times on their own wall clock (ISO with that zone's offset). */
export interface SessionParticipant {
  readonly id: string;
  readonly displayName: string;
  readonly timeZoneId: string;
  readonly localStart: string;
  readonly localEnd: string;
}

export interface BookedSession {
  readonly id: string;
  readonly exchangeId: string;
  readonly status: SessionStatus;
  /** Send this back when confirming; a stale one gets 409 `session.stale_revision`. */
  readonly revision: number;
  readonly provider: SessionParticipant;
  readonly learner: SessionParticipant;
  /** UTC. */
  readonly start: string;
  readonly end: string;
  readonly minutes: number;
  readonly scheduledById: string;
  readonly confirmations: readonly { readonly memberId: string; readonly confirmedAt: string }[];
  readonly confirmedByMe: boolean;
  readonly createdAt: string;
  readonly completedAt: string | null;
  readonly cancelledAt: string | null;
  readonly settlement: SettlementState;
  readonly settlementJournal: { readonly journalId: string; readonly postedAt: string } | null;
}

export interface SessionPage {
  readonly items: readonly BookedSession[];
  readonly total: number;
  readonly limit: number;
  readonly offset: number;
}

/** An ended session that waits for confirmations; `deltaMinutes` is what settling it does to this wallet. */
export interface PendingSettlement {
  readonly sessionId: string;
  readonly exchangeId: string;
  readonly minutes: number;
  readonly deltaMinutes: number;
  readonly end: string;
  readonly confirmedByMe: boolean;
  readonly confirmedByOther: boolean;
}

export interface WalletSummary {
  readonly balance: number;
  /** Minutes this member will spend as the learner of booked sessions. */
  readonly held: number;
  readonly available: number;
  readonly earned: number;
  readonly spent: number;
  /** What a bootstrap claim gives. */
  readonly bootstrapMinutes: number;
  readonly bootstrap: { readonly journalId: string; readonly minutes: number; readonly postedAt: string } | null;
  readonly awaitingConfirmation: readonly PendingSettlement[];
}

export interface WalletEntry {
  readonly id: string;
  readonly journalId: string;
  readonly kind: JournalKind;
  readonly postingType: PostingType;
  readonly deltaMinutes: number;
  readonly balanceAfter: number;
  readonly memo: string;
  readonly postedAt: string;
  readonly sessionId: string | null;
  readonly exchangeId: string | null;
  readonly counterpart: { readonly id: string; readonly displayName: string } | null;
}

export interface WalletEntryPage {
  readonly items: readonly WalletEntry[];
  readonly total: number;
  readonly limit: number;
  readonly offset: number;
}

function params(values: object): HttpParams {
  let result = new HttpParams();
  for (const [key, value] of Object.entries(values)) {
    if (value !== undefined && value !== null && value !== '') {
      result = result.set(key, String(value));
    }
  }
  return result;
}

/** `/api/v1/sessions`. */
@Injectable({ providedIn: 'root' })
export class SessionsApi {
  private readonly http = inject(HttpClient);
  private readonly base = '/api/v1/sessions';

  list(search: { exchangeId?: string; status?: SessionStatus; offset?: number; limit?: number }): Promise<SessionPage> {
    return firstValueFrom(this.http.get<SessionPage>(this.base, { params: params(search) }));
  }

  get(sessionId: string): Promise<BookedSession> {
    return firstValueFrom(this.http.get<BookedSession>(`${this.base}/${encodeURIComponent(sessionId)}`));
  }

  schedule(exchangeId: string, exchangeVersion: number, start: string): Promise<BookedSession> {
    return firstValueFrom(this.http.post<BookedSession>(this.base, { exchangeId, exchangeVersion, start }));
  }

  confirmCompletion(sessionId: string, revision: number): Promise<BookedSession> {
    return firstValueFrom(
      this.http.post<BookedSession>(`${this.base}/${encodeURIComponent(sessionId)}/confirm-completion`, { revision }),
    );
  }
}

/** `/api/v1/wallet`: only ever the signed-in member's own wallet. */
@Injectable({ providedIn: 'root' })
export class WalletApi {
  private readonly http = inject(HttpClient);
  private readonly base = '/api/v1/wallet';

  get(): Promise<WalletSummary> {
    return firstValueFrom(this.http.get<WalletSummary>(this.base));
  }

  entries(offset: number, limit: number): Promise<WalletEntryPage> {
    return firstValueFrom(this.http.get<WalletEntryPage>(`${this.base}/entries`, { params: params({ offset, limit }) }));
  }

  claimBootstrap(): Promise<WalletSummary> {
    return firstValueFrom(this.http.post<WalletSummary>(`${this.base}/bootstrap`, {}));
  }
}
