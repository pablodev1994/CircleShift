import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';

import type { PostKind } from '../posts/posts.api';

export const EXCHANGE_STATUSES = ['proposed', 'accepted', 'scheduled', 'completed', 'declined', 'expired', 'cancelled'] as const;
export const EXCHANGE_ROLES = ['received', 'sent'] as const;
export const WEEKDAYS = ['monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday', 'sunday'] as const;

export type ExchangeStatus = (typeof EXCHANGE_STATUSES)[number];
export type ExchangeRole = (typeof EXCHANGE_ROLES)[number];
export type Weekday = (typeof WEEKDAYS)[number];

export interface Participant {
  readonly id: string;
  readonly displayName: string;
}

export interface Exchange {
  readonly id: string;
  readonly status: ExchangeStatus;
  /** Send this back on every step; a stale one gets 409 `exchange.stale_version`. */
  readonly version: number;
  readonly post: { readonly id: string; readonly kind: PostKind; readonly title: string };
  readonly requester: Participant;
  readonly recipient: Participant;
  /** The participant who teaches in this exchange. */
  readonly providerId: string;
  readonly sessionMinutes: number;
  readonly message: string;
  readonly createdAt: string;
  readonly updatedAt: string;
  readonly expiresAt: string;
  readonly respondedAt: string | null;
}

export interface ExchangePage {
  readonly items: readonly Exchange[];
  readonly total: number;
  readonly limit: number;
  readonly offset: number;
}

export interface ExchangeEvent {
  readonly version: number;
  /** `null` when nobody acted, e.g. an invitation that expired. */
  readonly actorId: string | null;
  readonly fromStatus: ExchangeStatus | null;
  readonly toStatus: ExchangeStatus;
  readonly reason: string | null;
  readonly occurredAt: string;
}

/**
 * A suggested slot. `start`/`end` are UTC; the `requester*` and `recipient*`
 * values are the same moments with each member's own UTC offset, so their
 * wall-clock time can be read straight from the string.
 */
export interface Slot {
  readonly start: string;
  readonly end: string;
  readonly requesterStart: string;
  readonly requesterEnd: string;
  readonly recipientStart: string;
  readonly recipientEnd: string;
  /** A clock change in either zone moved this slot's edge. */
  readonly clockChange: boolean;
}

export interface ParticipantZone {
  readonly memberId: string;
  readonly timeZoneId: string;
  readonly hasAvailability: boolean;
}

export interface SlotSuggestions {
  readonly sessionMinutes: number;
  readonly windowStart: string;
  readonly windowEnd: string;
  readonly requester: ParticipantZone;
  readonly recipient: ParticipantZone;
  readonly slots: readonly Slot[];
}

/** One weekly window in the member's own wall-clock time (`HH:mm`, end may be `24:00`). */
export interface AvailabilityWindow {
  readonly day: Weekday;
  readonly start: string;
  readonly end: string;
}

export interface WeeklyAvailability {
  readonly timeZoneId: string;
  readonly windows: readonly AvailabilityWindow[];
}

export interface ExchangeSearch {
  readonly role?: ExchangeRole;
  readonly status?: ExchangeStatus;
  readonly offset?: number;
  readonly limit?: number;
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

/** `/api/v1/exchanges` and `/api/v1/members/me/availability`. */
@Injectable({ providedIn: 'root' })
export class ExchangesApi {
  private readonly http = inject(HttpClient);
  private readonly base = '/api/v1/exchanges';
  private readonly availabilityUrl = '/api/v1/members/me/availability';

  list(search: ExchangeSearch): Promise<ExchangePage> {
    return firstValueFrom(this.http.get<ExchangePage>(this.base, { params: params(search) }));
  }

  get(exchangeId: string): Promise<Exchange> {
    return firstValueFrom(this.http.get<Exchange>(`${this.base}/${encodeURIComponent(exchangeId)}`));
  }

  invite(postId: string, message: string | null): Promise<Exchange> {
    return firstValueFrom(this.http.post<Exchange>(this.base, { postId, message }));
  }

  accept(exchangeId: string, version: number): Promise<Exchange> {
    return firstValueFrom(this.http.post<Exchange>(`${this.base}/${encodeURIComponent(exchangeId)}/accept`, { version }));
  }

  decline(exchangeId: string, version: number, reason: string | null): Promise<Exchange> {
    return firstValueFrom(this.http.post<Exchange>(`${this.base}/${encodeURIComponent(exchangeId)}/decline`, { version, reason }));
  }

  cancel(exchangeId: string, version: number, reason: string | null): Promise<Exchange> {
    return firstValueFrom(this.http.post<Exchange>(`${this.base}/${encodeURIComponent(exchangeId)}/cancel`, { version, reason }));
  }

  events(exchangeId: string): Promise<readonly ExchangeEvent[]> {
    return firstValueFrom(this.http.get<readonly ExchangeEvent[]>(`${this.base}/${encodeURIComponent(exchangeId)}/events`));
  }

  slotSuggestions(exchangeId: string, days?: number): Promise<SlotSuggestions> {
    return firstValueFrom(
      this.http.get<SlotSuggestions>(`${this.base}/${encodeURIComponent(exchangeId)}/slot-suggestions`, { params: params({ days }) }),
    );
  }

  availability(): Promise<WeeklyAvailability> {
    return firstValueFrom(this.http.get<WeeklyAvailability>(this.availabilityUrl));
  }

  saveAvailability(week: WeeklyAvailability): Promise<WeeklyAvailability> {
    return firstValueFrom(this.http.put<WeeklyAvailability>(this.availabilityUrl, week));
  }
}
