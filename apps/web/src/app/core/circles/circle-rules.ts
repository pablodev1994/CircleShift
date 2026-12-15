import type { CircleEvent } from './circles.api';

/**
 * The circle and event rules the API enforces (services/api: Circle,
 * CircleEvent), mirrored so organizers see problems before they submit.
 * The API stays the authority.
 */
export const CIRCLE_LIMITS = {
  nameMin: 3,
  nameMax: 80,
  descriptionMax: 1000,
  titleMin: 3,
  titleMax: 80,
  capacityMin: 2,
  capacityMax: 50,
  minutesMin: 30,
  minutesMax: 240,
  minuteStep: 15,
  noticeMinutes: 60,
  leadDays: 90,
} as const;

/** Durations an organizer can pick: 30 to 240 minutes in quarter hours. */
export const EVENT_DURATIONS: readonly number[] = Array.from(
  { length: (CIRCLE_LIMITS.minutesMax - CIRCLE_LIMITS.minutesMin) / CIRCLE_LIMITS.minuteStep + 1 },
  (_, index) => CIRCLE_LIMITS.minutesMin + index * CIRCLE_LIMITS.minuteStep,
);

export function circleNameProblem(name: string): string | null {
  const trimmed = name.trim();
  if (trimmed.length < CIRCLE_LIMITS.nameMin || trimmed.length > CIRCLE_LIMITS.nameMax) {
    return `A circle name has ${CIRCLE_LIMITS.nameMin} to ${CIRCLE_LIMITS.nameMax} characters.`;
  }
  return null;
}

export function descriptionProblem(text: string): string | null {
  return text.trim().length > CIRCLE_LIMITS.descriptionMax ? `Use at most ${CIRCLE_LIMITS.descriptionMax} characters.` : null;
}

export interface EventDraft {
  readonly title: string;
  readonly description: string;
  /** The value of a `datetime-local` input, read in the browser's time zone. */
  readonly startLocal: string;
  readonly minutes: number;
  readonly capacity: number;
}

export type EventField = 'title' | 'description' | 'startLocal' | 'minutes' | 'capacity';

/**
 * Checks a new event and returns its problems by field, or the UTC start
 * instant when there are none. A local time that does not exist (skipped by
 * a clock change) is read by the browser as the next valid instant, and the
 * quarter-hour check then runs on that instant.
 */
export function checkEventDraft(
  draft: EventDraft,
  now: Date,
): { readonly problems: Partial<Record<EventField, string>>; readonly startAt: string | null } {
  const problems: Partial<Record<EventField, string>> = {};
  const title = draft.title.trim();
  if (title.length < CIRCLE_LIMITS.titleMin || title.length > CIRCLE_LIMITS.titleMax || /\p{Cc}/u.test(title)) {
    problems.title = `An event title has ${CIRCLE_LIMITS.titleMin} to ${CIRCLE_LIMITS.titleMax} characters.`;
  }

  const description = descriptionProblem(draft.description);
  if (description) problems.description = description;

  if (!EVENT_DURATIONS.includes(draft.minutes)) {
    problems.minutes = `An event lasts ${CIRCLE_LIMITS.minutesMin} to ${CIRCLE_LIMITS.minutesMax} minutes in steps of ${CIRCLE_LIMITS.minuteStep}.`;
  }

  if (!Number.isInteger(draft.capacity) || draft.capacity < CIRCLE_LIMITS.capacityMin || draft.capacity > CIRCLE_LIMITS.capacityMax) {
    problems.capacity = `An event has ${CIRCLE_LIMITS.capacityMin} to ${CIRCLE_LIMITS.capacityMax} seats.`;
  }

  let startAt: string | null = null;
  const start = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}$/.test(draft.startLocal) ? new Date(draft.startLocal) : null;
  if (!start || Number.isNaN(start.getTime())) {
    problems.startLocal = 'Pick a date and a start time.';
  } else if (start.getUTCMinutes() % CIRCLE_LIMITS.minuteStep !== 0 || start.getUTCSeconds() !== 0) {
    problems.startLocal = 'Start on a quarter hour (:00, :15, :30 or :45).';
  } else if (start.getTime() < now.getTime() + CIRCLE_LIMITS.noticeMinutes * 60_000) {
    problems.startLocal = 'Events start at least 1 hour ahead.';
  } else if (start.getTime() > now.getTime() + CIRCLE_LIMITS.leadDays * 86_400_000) {
    problems.startLocal = `Events start at most ${CIRCLE_LIMITS.leadDays} days ahead.`;
  } else {
    startAt = start.toISOString();
  }

  return { problems, startAt: Object.keys(problems).length === 0 ? startAt : null };
}

/** Seats in words, for the event card and the screen reader. */
export function seatSummary(event: Pick<CircleEvent, 'status' | 'capacity' | 'reserved' | 'seatsLeft'>): string {
  if (event.status === 'cancelled') return 'Cancelled';
  if (event.seatsLeft === 0) return `Full · ${event.capacity} of ${event.capacity} seats taken`;
  return `${event.seatsLeft} of ${event.capacity} ${event.capacity === 1 ? 'seat' : 'seats'} left`;
}

/** Why the caller cannot take a seat, or null when they can (or already hold one). */
export function reservationBlocker(event: CircleEvent): string | null {
  if (event.myReservation) return null;
  if (event.status === 'cancelled') return 'This event was cancelled.';
  if (event.started) return 'This event has started; seats can no longer change.';
  if (!event.isMember) return 'Join the circle to take a seat.';
  if (event.seatsLeft === 0) return 'Every seat is taken.';
  return null;
}

/** Plain-language messages for the 409s the event page can meet. */
export function eventConflictMessage(code: string, fallback: string): string {
  switch (code) {
    case 'event.full':
      return 'The last seat was just taken. The seat counts are up to date now.';
    case 'event.cancelled':
      return 'The organizer cancelled this event.';
    case 'event.already_started':
      return 'This event has started; seats can no longer change.';
    case 'event.stale_version':
      return 'Seats changed while you were looking. Check the event again before cancelling.';
    case 'circle.members_only':
      return 'Only members of this circle can take seats.';
    default:
      return fallback;
  }
}
