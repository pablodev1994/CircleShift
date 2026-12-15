import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';

import type { SkillCategory } from '../posts/posts.api';

export type CircleRole = 'organizer' | 'member';
export type EventStatus = 'scheduled' | 'cancelled';

/** `GET /api/v1/circles/{id}` as the caller sees it. */
export interface Circle {
  readonly id: string;
  readonly name: string;
  readonly topic: SkillCategory;
  readonly description: string;
  readonly organizerId: string;
  readonly organizerName: string | null;
  readonly memberCount: number;
  /** Null when the caller is not an active member. */
  readonly myRole: CircleRole | null;
  readonly nextEventAt: string | null;
  readonly createdAt: string;
}

export interface CirclePage {
  readonly items: readonly Circle[];
  readonly total: number;
  readonly limit: number;
  readonly offset: number;
}

export interface RosterEntry {
  readonly memberId: string;
  readonly displayName: string;
  readonly role: CircleRole;
  readonly joinedAt: string;
}

/** Members only; hidden and blocked profiles are counted in `notListed`, never named. */
export interface Roster {
  readonly members: readonly RosterEntry[];
  readonly notListed: number;
}

/** An event with seat counts; who holds the seats is never sent. */
export interface CircleEvent {
  readonly id: string;
  readonly circleId: string;
  readonly circleName: string;
  readonly title: string;
  readonly description: string;
  readonly startAt: string;
  readonly endAt: string;
  readonly minutes: number;
  readonly capacity: number;
  readonly reserved: number;
  readonly seatsLeft: number;
  readonly status: EventStatus;
  /** Send back when cancelling; a stale one gets 409 `event.stale_version`. */
  readonly version: number;
  readonly started: boolean;
  readonly reservable: boolean;
  readonly myReservation: boolean;
  readonly isMember: boolean;
  readonly isOrganizer: boolean;
}

export interface NewEvent {
  readonly title: string;
  readonly description: string | null;
  /** UTC instant on a quarter hour. */
  readonly startAt: string;
  readonly minutes: number;
  readonly capacity: number;
}

@Injectable({ providedIn: 'root' })
export class CirclesApi {
  private readonly http = inject(HttpClient);

  list(filter: { topic?: SkillCategory | null; mine?: boolean }, offset = 0, limit = 20): Promise<CirclePage> {
    let params = new HttpParams().set('offset', offset).set('limit', limit);
    if (filter.topic) params = params.set('topic', filter.topic);
    if (filter.mine) params = params.set('mine', true);
    return firstValueFrom(this.http.get<CirclePage>('/api/v1/circles', { params }));
  }

  create(name: string, topic: SkillCategory, description: string | null): Promise<Circle> {
    return firstValueFrom(this.http.post<Circle>('/api/v1/circles', { name, topic, description }));
  }

  get(circleId: string): Promise<Circle> {
    return firstValueFrom(this.http.get<Circle>(`/api/v1/circles/${encodeURIComponent(circleId)}`));
  }

  /** 201 when joined now, 200 when already a member; both resolve. */
  join(circleId: string): Promise<Circle> {
    return firstValueFrom(this.http.put<Circle>(`/api/v1/circles/${encodeURIComponent(circleId)}/membership`, {}));
  }

  leave(circleId: string): Promise<unknown> {
    return firstValueFrom(this.http.delete(`/api/v1/circles/${encodeURIComponent(circleId)}/membership`));
  }

  roster(circleId: string): Promise<Roster> {
    return firstValueFrom(this.http.get<Roster>(`/api/v1/circles/${encodeURIComponent(circleId)}/members`));
  }

  events(circleId: string, when: 'upcoming' | 'past' = 'upcoming'): Promise<readonly CircleEvent[]> {
    const params = new HttpParams().set('when', when);
    return firstValueFrom(this.http.get<readonly CircleEvent[]>(`/api/v1/circles/${encodeURIComponent(circleId)}/events`, { params }));
  }

  schedule(circleId: string, event: NewEvent): Promise<CircleEvent> {
    return firstValueFrom(this.http.post<CircleEvent>(`/api/v1/circles/${encodeURIComponent(circleId)}/events`, event));
  }

  event(eventId: string): Promise<CircleEvent> {
    return firstValueFrom(this.http.get<CircleEvent>(`/api/v1/circle-events/${encodeURIComponent(eventId)}`));
  }

  /** 201 for a new seat, 200 when the caller already held one; 409 `event.full` when none is left. */
  reserve(eventId: string): Promise<CircleEvent> {
    return firstValueFrom(this.http.put<CircleEvent>(`/api/v1/circle-events/${encodeURIComponent(eventId)}/reservation`, {}));
  }

  release(eventId: string): Promise<CircleEvent> {
    return firstValueFrom(this.http.delete<CircleEvent>(`/api/v1/circle-events/${encodeURIComponent(eventId)}/reservation`));
  }

  cancel(eventId: string, version: number): Promise<CircleEvent> {
    return firstValueFrom(this.http.post<CircleEvent>(`/api/v1/circle-events/${encodeURIComponent(eventId)}/cancel`, { version }));
  }
}
