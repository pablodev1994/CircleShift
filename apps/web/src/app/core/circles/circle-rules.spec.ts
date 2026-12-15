import type { CircleEvent } from './circles.api';
import { EVENT_DURATIONS, checkEventDraft, circleNameProblem, eventConflictMessage, reservationBlocker, seatSummary } from './circle-rules';

const base: CircleEvent = {
  id: 'e1',
  circleId: 'c1',
  circleName: 'Spanish over coffee',
  title: 'Café chat',
  description: '',
  startAt: '2026-12-20T18:00:00Z',
  endAt: '2026-12-20T19:00:00Z',
  minutes: 60,
  capacity: 5,
  reserved: 3,
  seatsLeft: 2,
  status: 'scheduled',
  version: 4,
  started: false,
  reservable: true,
  myReservation: false,
  isMember: true,
  isOrganizer: false,
};

/** A local `datetime-local` value for `date` in the browser's zone. */
function local(date: Date): string {
  const pad = (value: number) => String(value).padStart(2, '0');
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}T${pad(date.getHours())}:${pad(date.getMinutes())}`;
}

describe('circle rules', () => {
  const now = new Date('2026-12-15T10:07:00Z');
  const draft = { title: 'Café chat', description: '', minutes: 60, capacity: 8 };

  it('offers durations from 30 to 240 minutes in quarter hours', () => {
    expect(EVENT_DURATIONS[0]).toBe(30);
    expect(EVENT_DURATIONS.at(-1)).toBe(240);
    expect(EVENT_DURATIONS.length).toBe(15);
  });

  it('checks circle names like the API', () => {
    expect(circleNameProblem('  ab ')).toContain('3 to 80');
    expect(circleNameProblem('Spanish over coffee')).toBeNull();
    expect(circleNameProblem('x'.repeat(81))).toContain('3 to 80');
  });

  it('accepts a quarter-hour start between 1 hour and 90 days ahead and sends UTC', () => {
    const start = new Date('2026-12-16T18:30:00Z');
    const result = checkEventDraft({ ...draft, startLocal: local(start) }, now);
    expect(result.problems).toEqual({});
    expect(result.startAt).toBe('2026-12-16T18:30:00.000Z');
  });

  it('refuses off-quarter, too soon and too far starts', () => {
    const offQuarter = checkEventDraft({ ...draft, startLocal: local(new Date('2026-12-16T18:20:00Z')) }, now);
    expect(offQuarter.problems.startLocal).toContain('quarter hour');
    const soon = checkEventDraft({ ...draft, startLocal: local(new Date('2026-12-15T11:00:00Z')) }, now);
    expect(soon.problems.startLocal).toContain('1 hour');
    const far = checkEventDraft({ ...draft, startLocal: local(new Date('2027-03-20T10:00:00Z')) }, now);
    expect(far.problems.startLocal).toContain('90 days');
    expect(checkEventDraft({ ...draft, startLocal: '' }, now).problems.startLocal).toContain('Pick a date');
  });

  it('checks title, capacity and length together', () => {
    const result = checkEventDraft({ title: 'Hi', description: '', minutes: 50, capacity: 51, startLocal: '' }, now);
    expect(Object.keys(result.problems).sort()).toEqual(['capacity', 'minutes', 'startLocal', 'title']);
    expect(result.startAt).toBeNull();
    expect(checkEventDraft({ ...draft, capacity: 1, startLocal: '' }, now).problems.capacity).toContain('2 to 50');
  });

  it('describes seats and why a seat cannot be taken', () => {
    expect(seatSummary(base)).toBe('2 of 5 seats left');
    expect(seatSummary({ ...base, reserved: 5, seatsLeft: 0 })).toBe('Full · 5 of 5 seats taken');
    expect(seatSummary({ ...base, status: 'cancelled', seatsLeft: 0 })).toBe('Cancelled');

    expect(reservationBlocker(base)).toBeNull();
    expect(reservationBlocker({ ...base, isMember: false })).toContain('Join the circle');
    expect(reservationBlocker({ ...base, seatsLeft: 0 })).toContain('Every seat');
    expect(reservationBlocker({ ...base, started: true })).toContain('started');
    expect(reservationBlocker({ ...base, status: 'cancelled' })).toContain('cancelled');
    expect(reservationBlocker({ ...base, myReservation: true, seatsLeft: 0 })).toBeNull();
  });

  it('explains seat conflicts in plain words', () => {
    expect(eventConflictMessage('event.full', 'x')).toContain('last seat was just taken');
    expect(eventConflictMessage('event.stale_version', 'x')).toContain('Seats changed');
    expect(eventConflictMessage('something.else', 'fallback')).toBe('fallback');
  });
});
