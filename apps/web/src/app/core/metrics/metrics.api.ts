import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';

/**
 * One UTC week (Monday to Sunday) of `community-metrics.v1`. A `null` count
 * was withheld: it was 1 to `minimumGroupSize − 1`, and so was everything
 * derived from it.
 */
export interface WeekFigures {
  readonly weekStart: string;
  /** False for the week still running. */
  readonly complete: boolean;
  readonly invitationsSent: number | null;
  readonly sessionsCompleted: number | null;
  readonly minutesExchanged: number | null;
  readonly activeMembers: number | null;
  readonly newMembers: number | null;
  readonly eventReservations: number | null;
  readonly eventsHeld: number;
  readonly seatsOffered: number;
  readonly seatsFilled: number | null;
  /** 0–1, three decimals. */
  readonly fillRate: number | null;
}

export interface CohortFigures {
  readonly weekStart: string;
  /** True once the four follow-up weeks are over. */
  readonly settled: boolean;
  readonly members: number | null;
  readonly returned: number | null;
  readonly rate: number | null;
}

export interface CommunityReport {
  readonly policy: string;
  readonly minimumGroupSize: number;
  readonly generatedAt: string;
  readonly weeks: readonly WeekFigures[];
  readonly retention: readonly CohortFigures[];
}

export const METRIC_WEEKS = { min: 1, max: 26, default: 8 } as const;

@Injectable({ providedIn: 'root' })
export class MetricsApi {
  private readonly http = inject(HttpClient);

  community(weeks: number): Promise<CommunityReport> {
    const params = new HttpParams().set('weeks', weeks);
    return firstValueFrom(this.http.get<CommunityReport>('/api/v1/metrics/community', { params }));
  }
}
