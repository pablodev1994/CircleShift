import type { CohortFigures, CommunityReport, WeekFigures } from './metrics.api';
import { METRIC_WEEKS } from './metrics.api';

/** Week counts the dashboard offers; the API accepts 1–26. */
export const WEEK_CHOICES: readonly number[] = [4, 8, 12, 26];

/** Reads `?weeks=` from the URL; anything else falls back to the default. */
export function parseWeeks(value: string | null | undefined): number {
  if (!value || !/^\d{1,2}$/.test(value)) return METRIC_WEEKS.default;
  const weeks = Number(value);
  return weeks >= METRIC_WEEKS.min && weeks <= METRIC_WEEKS.max ? weeks : METRIC_WEEKS.default;
}

export const WITHHELD = 'Withheld';

/** A count, or "Withheld" for the small counts the API leaves out. */
export function formatCount(value: number | null): string {
  return value === null ? WITHHELD : value.toLocaleString('en-GB');
}

/** A 0–1 share as a whole percent, or "Withheld"; `empty` when there was nothing to divide. */
export function formatRate(value: number | null, empty = '—'): string {
  if (value === null) return empty;
  return `${Math.round(value * 100)} %`;
}

/** "14 Dec 2026" for a week start date (`yyyy-MM-dd`, UTC). */
export function formatWeek(date: string): string {
  const parsed = new Date(`${date}T00:00:00Z`);
  if (Number.isNaN(parsed.getTime())) return date;
  return new Intl.DateTimeFormat('en-GB', { day: 'numeric', month: 'short', year: 'numeric', timeZone: 'UTC' }).format(parsed);
}

export interface MetricDefinition {
  readonly key: keyof WeekFigures;
  readonly label: string;
  readonly definition: string;
}

/** Every weekly column with its definition; docs/circles/events-and-metrics.md repeats these words. */
export const WEEK_METRICS: readonly MetricDefinition[] = [
  { key: 'activeMembers', label: 'Active members', definition: 'Distinct members who invited, answered an invitation, completed a session or reserved a seat in the week.' },
  { key: 'newMembers', label: 'New members', definition: 'Active members whose first activity ever falls in the week.' },
  { key: 'invitationsSent', label: 'Invitations', definition: 'Exchange invitations sent in the week.' },
  { key: 'sessionsCompleted', label: 'Sessions completed', definition: 'Sessions both members confirmed, counted in the week of completion.' },
  { key: 'minutesExchanged', label: 'Minutes exchanged', definition: 'Minutes of those completed sessions; withheld with the session count.' },
  { key: 'eventReservations', label: 'Seat reservations', definition: 'Event seats taken in the week and still held; seats given back are left out.' },
  { key: 'eventsHeld', label: 'Events held', definition: 'Circle events that started in the week, cancelled events left out. Never withheld: it counts events, not people.' },
  { key: 'seatsOffered', label: 'Seats offered', definition: 'Capacity of those events.' },
  { key: 'seatsFilled', label: 'Seats filled', definition: 'Seats still reserved at those events.' },
  { key: 'fillRate', label: 'Seat fill', definition: 'Seats filled ÷ seats offered.' },
];

export interface DashboardSummary {
  /** The latest complete week, or null when the report has none. */
  readonly week: WeekFigures | null;
  /** The most recent settled cohort with a reported size. */
  readonly cohort: CohortFigures | null;
  readonly withheldCells: number;
}

/** Headline figures: the last complete week and the newest settled cohort. */
export function summarize(report: CommunityReport): DashboardSummary {
  const complete = report.weeks.filter((week) => week.complete);
  const settled = report.retention.filter((cohort) => cohort.settled && cohort.members !== null);
  const withheldCells = report.weeks.reduce(
    (count, week) => count + WEEK_METRICS.filter((metric) => metric.key !== 'fillRate' && week[metric.key] === null).length,
    0,
  );
  return {
    week: complete.at(-1) ?? null,
    cohort: settled.at(-1) ?? null,
    withheldCells,
  };
}

/** Bar width (0–100) of a value against the largest reported value in the column. */
export function barPercent(value: number | null, column: readonly (number | null)[]): number {
  const largest = Math.max(0, ...column.filter((item): item is number => item !== null));
  if (value === null || largest === 0) return 0;
  return Math.round((value / largest) * 100);
}
