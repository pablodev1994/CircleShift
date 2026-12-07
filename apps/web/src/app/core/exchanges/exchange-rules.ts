import type { AvailabilityWindow, Exchange, ExchangeRole, ExchangeStatus, Participant, Weekday } from './exchanges.api';
import { EXCHANGE_ROLES, EXCHANGE_STATUSES, WEEKDAYS } from './exchanges.api';

/** Mirrors the API (`Exchange`, `AvailabilityWindow`); the API still decides. */
export const EXCHANGE_LIMITS = {
  messageMax: 500,
  reasonMax: 300,
  windowsMax: 28,
  stepMinutes: 15,
} as const;

export const STATUS_LABELS: Readonly<Record<ExchangeStatus, string>> = {
  proposed: 'Waiting for an answer',
  accepted: 'Accepted',
  scheduled: 'Session booked',
  completed: 'Completed',
  declined: 'Declined',
  expired: 'Expired',
  cancelled: 'Cancelled',
};

export const ROLE_LABELS: Readonly<Record<ExchangeRole, string>> = {
  received: 'Received',
  sent: 'Sent',
};

export const WEEKDAY_LABELS: Readonly<Record<Weekday, string>> = {
  monday: 'Monday',
  tuesday: 'Tuesday',
  wednesday: 'Wednesday',
  thursday: 'Thursday',
  friday: 'Friday',
  saturday: 'Saturday',
  sunday: 'Sunday',
};

const SHORT_DAYS = ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat'] as const;
const SHORT_MONTHS = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'] as const;

export function parseExchangeStatus(value: string | undefined): ExchangeStatus | undefined {
  return (EXCHANGE_STATUSES as readonly string[]).includes(value ?? '') ? (value as ExchangeStatus) : undefined;
}

export function parseExchangeRole(value: string | undefined): ExchangeRole {
  return (EXCHANGE_ROLES as readonly string[]).includes(value ?? '') ? (value as ExchangeRole) : 'received';
}

function pad(value: number): string {
  return value.toString().padStart(2, '0');
}

/** Quarter-hour times; starts run 00:00–23:45, ends 00:15–24:00. */
export function timeOptions(kind: 'start' | 'end'): readonly string[] {
  const result: string[] = [];
  const first = kind === 'start' ? 0 : EXCHANGE_LIMITS.stepMinutes;
  const last = kind === 'start' ? 1440 - EXCHANGE_LIMITS.stepMinutes : 1440;
  for (let minutes = first; minutes <= last; minutes += EXCHANGE_LIMITS.stepMinutes) {
    result.push(`${pad(Math.floor(minutes / 60))}:${pad(minutes % 60)}`);
  }
  return result;
}

/** `HH:mm` → minutes after midnight, or `null` if it is not a quarter hour between 00:00 and 24:00. */
export function minutesOf(time: string): number | null {
  const match = /^(\d{2}):(\d{2})$/.exec(time);
  if (!match) return null;
  const minutes = Number(match[1]) * 60 + Number(match[2]);
  if (Number(match[2]) > 59 || minutes > 1440 || minutes % EXCHANGE_LIMITS.stepMinutes !== 0) return null;
  return minutes;
}

export interface WeekProblem {
  /** Index of the window, or `null` for the whole week. */
  readonly index: number | null;
  readonly message: string;
}

/** The API's week rules, checked before saving so mistakes show next to the window. */
export function weekProblems(windows: readonly AvailabilityWindow[]): readonly WeekProblem[] {
  const problems: WeekProblem[] = [];
  if (windows.length > EXCHANGE_LIMITS.windowsMax) {
    problems.push({ index: null, message: `Use at most ${EXCHANGE_LIMITS.windowsMax} weekly windows.` });
  }

  const valid: { index: number; day: number; start: number; end: number }[] = [];
  windows.forEach((window, index) => {
    const start = minutesOf(window.start);
    const end = minutesOf(window.end);
    const day = WEEKDAYS.indexOf(window.day);
    if (day < 0) {
      problems.push({ index, message: 'Choose a weekday.' });
    } else if (start === null || end === null || start >= 1440 || end === 0) {
      problems.push({ index, message: 'Use times such as 18:30, in 15-minute steps.' });
    } else if (end <= start) {
      problems.push({ index, message: 'End after the start, on the same day. For a late evening, end at 24:00.' });
    } else {
      valid.push({ index, day, start, end });
    }
  });

  valid.sort((a, b) => a.day - b.day || a.start - b.start);
  valid.forEach((current, i) => {
    const previous = i > 0 ? valid[i - 1] : undefined;
    const earlier = previous ? windows[previous.index] : undefined;
    if (previous && earlier && current.day === previous.day && current.start < previous.end) {
      problems.push({
        index: current.index,
        message: `Overlaps ${WEEKDAY_LABELS[earlier.day]} ${earlier.start}–${earlier.end}.`,
      });
    }
  });
  return problems;
}

/** Monday first, then by start. */
export function sortWeek(windows: readonly AvailabilityWindow[]): AvailabilityWindow[] {
  return [...windows].sort(
    (a, b) => WEEKDAYS.indexOf(a.day) - WEEKDAYS.indexOf(b.day) || (minutesOf(a.start) ?? 0) - (minutesOf(b.start) ?? 0),
  );
}

export function totalMinutes(windows: readonly AvailabilityWindow[]): number {
  return windows.reduce((sum, window) => {
    const start = minutesOf(window.start);
    const end = minutesOf(window.end);
    return start !== null && end !== null && end > start ? sum + end - start : sum;
  }, 0);
}

export interface WallClock {
  /** e.g. `Sat 20 Mar 2027` */
  readonly date: string;
  /** e.g. `15:00` */
  readonly time: string;
  /** e.g. `UTC+01:00`, or `UTC` */
  readonly offset: string;
}

const OFFSET_DATE_TIME = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2})(?::\d{2}(?:\.\d+)?)?(Z|[+-]\d{2}:\d{2})$/;

/**
 * Reads the wall clock straight from an ISO date-time with an offset, as the
 * API writes each participant's slot times. No conversion happens in the
 * browser, so what a member sees does not depend on the viewer's zone.
 */
export function wallClock(iso: string): WallClock | null {
  const match = OFFSET_DATE_TIME.exec(iso);
  if (!match) return null;
  const [, year, month, day, hour, minute, offset] = match;
  const weekday = new Date(Date.UTC(Number(year), Number(month) - 1, Number(day))).getUTCDay();
  return {
    date: `${SHORT_DAYS[weekday]} ${Number(day)} ${SHORT_MONTHS[Number(month) - 1]} ${year}`,
    time: `${hour}:${minute}`,
    offset: offset === 'Z' || offset === '+00:00' ? 'UTC' : `UTC${offset}`,
  };
}

/** `Sat 20 Mar 2027, 15:00–16:00 (UTC+01:00)`; the end date is added when it differs. */
export function wallClockRange(startIso: string, endIso: string): string {
  const start = wallClock(startIso);
  const end = wallClock(endIso);
  if (!start || !end) return `${startIso} – ${endIso}`;
  const endPart = end.date === start.date ? end.time : `${end.date}, ${end.time}`;
  const offsets = start.offset === end.offset ? start.offset : `${start.offset} → ${end.offset}`;
  return `${start.date}, ${start.time}–${endPart} (${offsets})`;
}

/** A moment in the viewer's own browser zone, for timestamps such as "expires". */
export function formatInstant(iso: string, timeZone?: string): string {
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) return iso;
  return new Intl.DateTimeFormat('en-GB', {
    weekday: 'short',
    day: 'numeric',
    month: 'short',
    year: 'numeric',
    hour: '2-digit',
    minute: '2-digit',
    timeZoneName: 'short',
    ...(timeZone ? { timeZone } : {}),
  }).format(date);
}

export interface ExchangeActions {
  readonly accept: boolean;
  readonly decline: boolean;
  /** The requester takes back an unanswered invitation. */
  readonly withdraw: boolean;
  /** Either participant calls off an accepted exchange, or a booked one before its session starts. */
  readonly cancel: boolean;
}

/** What the viewer may do next; buttons only, the API checks again. */
export function actionsFor(exchange: Exchange, memberId: string | undefined): ExchangeActions {
  const proposed = exchange.status === 'proposed';
  const isRecipient = memberId === exchange.recipient.id;
  const isRequester = memberId === exchange.requester.id;
  return {
    accept: proposed && isRecipient,
    decline: proposed && isRecipient,
    withdraw: proposed && isRequester,
    cancel: (exchange.status === 'accepted' || exchange.status === 'scheduled') && (isRecipient || isRequester),
  };
}

/** The other participant, from the viewer's side. */
export function counterpart(exchange: Exchange, memberId: string | undefined): Participant {
  return memberId === exchange.requester.id ? exchange.recipient : exchange.requester;
}

/** Who teaches, in words. */
export function providerLabel(exchange: Exchange, memberId: string | undefined): string {
  if (exchange.providerId === memberId) return 'You teach';
  const provider = exchange.providerId === exchange.requester.id ? exchange.requester : exchange.recipient;
  return `${provider.displayName} teaches`;
}

/** Friendlier text for the exchange error codes a member can run into. */
export function exchangeProblem(code: string, message: string): string {
  switch (code) {
    case 'exchange.already_open':
      return 'You already have an open invitation for this post. You can find it under Sent exchanges.';
    case 'exchange.stale_version':
      return 'This exchange changed in another tab or by the other member. It has been reloaded; check it and try again.';
    case 'exchange.expired':
      return 'This invitation expired before it was answered. It has been reloaded.';
    case 'exchange.invalid_transition':
      return `${message} It has been reloaded.`;
    case 'exchange.profile_hidden':
      return `${message} You can change your visibility on your profile page.`;
    case 'exchange.unavailable':
      return 'This exchange can no longer go ahead between the two of you.';
    case 'exchange.limit_reached':
      return `${message} Withdraw an invitation you no longer need first.`;
    default:
      return message;
  }
}
