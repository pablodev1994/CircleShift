import type { AvailabilityWindow, Exchange } from './exchanges.api';
import {
  actionsFor,
  counterpart,
  exchangeProblem,
  minutesOf,
  providerLabel,
  sortWeek,
  timeOptions,
  totalMinutes,
  wallClock,
  wallClockRange,
  weekProblems,
} from './exchange-rules';

const exchange: Exchange = {
  id: 'x1',
  status: 'proposed',
  version: 1,
  post: { id: 'p1', kind: 'offer', title: 'Portrait lighting' },
  requester: { id: 'laura', displayName: 'Laura M.' },
  recipient: { id: 'tomas', displayName: 'Tomás R.' },
  providerId: 'tomas',
  sessionMinutes: 60,
  message: '',
  createdAt: '2027-03-20T10:00:00+00:00',
  updatedAt: '2027-03-20T10:00:00+00:00',
  expiresAt: '2027-03-27T10:00:00+00:00',
  respondedAt: null,
};

describe('exchange rules', () => {
  describe('wallClock', () => {
    it('reads the time and offset from the string, not the browser zone', () => {
      // The same instant on both sides of the European clock change.
      expect(wallClock('2027-03-27T15:00:00+01:00')).toEqual({ date: 'Sat 27 Mar 2027', time: '15:00', offset: 'UTC+01:00' });
      expect(wallClock('2027-03-28T16:00:00+02:00')).toEqual({ date: 'Sun 28 Mar 2027', time: '16:00', offset: 'UTC+02:00' });
      expect(wallClock('2027-03-28T09:00:00-05:00')).toEqual({ date: 'Sun 28 Mar 2027', time: '09:00', offset: 'UTC-05:00' });
    });

    it('handles UTC, fractions and half-hour offsets', () => {
      expect(wallClock('2027-03-28T14:00:00Z')?.offset).toBe('UTC');
      expect(wallClock('2027-03-28T14:00:00+00:00')?.offset).toBe('UTC');
      expect(wallClock('2027-03-28T19:30:00.0000000+05:30')).toEqual({ date: 'Sun 28 Mar 2027', time: '19:30', offset: 'UTC+05:30' });
      expect(wallClock('not a date')).toBeNull();
    });

    it('formats ranges, adding the end date and both offsets when they differ', () => {
      expect(wallClockRange('2027-03-20T15:00:00+01:00', '2027-03-20T16:00:00+01:00')).toBe('Sat 20 Mar 2027, 15:00–16:00 (UTC+01:00)');
      expect(wallClockRange('2027-03-28T01:30:00+01:00', '2027-03-28T03:30:00+02:00')).toBe(
        'Sun 28 Mar 2027, 01:30–03:30 (UTC+01:00 → UTC+02:00)',
      );
      expect(wallClockRange('2027-04-02T23:30:00-05:00', '2027-04-03T00:30:00-05:00')).toBe(
        'Fri 2 Apr 2027, 23:30–Sat 3 Apr 2027, 00:30 (UTC-05:00)',
      );
    });
  });

  describe('weekly windows', () => {
    const w = (day: AvailabilityWindow['day'], start: string, end: string): AvailabilityWindow => ({ day, start, end });

    it('offers quarter hours, with 24:00 only as an end', () => {
      expect(timeOptions('start').length).toBe(96);
      expect(timeOptions('start').at(-1)).toBe('23:45');
      expect(timeOptions('end')[0]).toBe('00:15');
      expect(timeOptions('end').at(-1)).toBe('24:00');
      expect(minutesOf('24:00')).toBe(1440);
      expect(minutesOf('18:10')).toBeNull();
      expect(minutesOf('24:15')).toBeNull();
    });

    it('accepts touching windows and rejects overlaps on the same day only', () => {
      expect(weekProblems([w('monday', '09:00', '12:00'), w('monday', '12:00', '13:00'), w('tuesday', '10:00', '11:00')])).toEqual([]);

      const problems = weekProblems([w('monday', '09:00', '12:00'), w('tuesday', '09:00', '12:00'), w('monday', '11:45', '13:00')]);
      expect(problems).toEqual([{ index: 2, message: 'Overlaps Monday 09:00–12:00.' }]);
    });

    it('rejects empty or backwards windows and odd steps', () => {
      expect(weekProblems([w('friday', '18:00', '18:00')])[0]?.index).toBe(0);
      expect(weekProblems([w('friday', '22:00', '01:00')])[0]?.message).toContain('24:00');
      expect(weekProblems([w('friday', '18:10', '19:00')])[0]?.message).toContain('15-minute');
      expect(weekProblems([w('friday', '22:00', '24:00')])).toEqual([]);
    });

    it('limits the week to 28 windows', () => {
      const many = Array.from({ length: 29 }, (_, i) => w('monday', minutesToTime(i * 30), minutesToTime(i * 30 + 15)));
      expect(weekProblems(many)).toEqual([{ index: null, message: 'Use at most 28 weekly windows.' }]);
    });

    it('sorts Monday first and totals the hours', () => {
      const week = [w('sunday', '10:00', '11:00'), w('monday', '18:00', '20:00'), w('monday', '07:00', '07:30')];
      expect(sortWeek(week).map((x) => `${x.day} ${x.start}`)).toEqual(['monday 07:00', 'monday 18:00', 'sunday 10:00']);
      expect(totalMinutes(week)).toBe(210);
    });
  });

  describe('exchange actions', () => {
    it('lets the recipient answer and the requester withdraw a proposed invitation', () => {
      expect(actionsFor(exchange, 'tomas')).toEqual({ accept: true, decline: true, withdraw: false, cancel: false });
      expect(actionsFor(exchange, 'laura')).toEqual({ accept: false, decline: false, withdraw: true, cancel: false });
      expect(actionsFor(exchange, 'someone-else')).toEqual({ accept: false, decline: false, withdraw: false, cancel: false });
    });

    it('lets either participant cancel an accepted exchange and nothing after that', () => {
      const accepted: Exchange = { ...exchange, status: 'accepted' };
      expect(actionsFor(accepted, 'laura').cancel).toBeTrue();
      expect(actionsFor(accepted, 'tomas').cancel).toBeTrue();
      for (const status of ['declined', 'expired', 'cancelled'] as const) {
        expect(Object.values(actionsFor({ ...exchange, status }, 'tomas'))).not.toContain(true);
      }
    });

    it('names the other participant and who teaches', () => {
      expect(counterpart(exchange, 'laura').displayName).toBe('Tomás R.');
      expect(counterpart(exchange, 'tomas').displayName).toBe('Laura M.');
      expect(providerLabel(exchange, 'tomas')).toBe('You teach');
      expect(providerLabel(exchange, 'laura')).toBe('Tomás R. teaches');
    });

    it('explains conflicts in plain words', () => {
      expect(exchangeProblem('exchange.already_open', 'x')).toContain('Sent exchanges');
      expect(exchangeProblem('exchange.stale_version', 'x')).toContain('reloaded');
      expect(exchangeProblem('exchange.something_new', 'As the API said.')).toBe('As the API said.');
    });
  });
});

function minutesToTime(minutes: number): string {
  return `${String(Math.floor(minutes / 60)).padStart(2, '0')}:${String(minutes % 60).padStart(2, '0')}`;
}
