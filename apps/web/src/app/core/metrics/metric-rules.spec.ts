import type { CommunityReport, WeekFigures } from './metrics.api';
import { WEEK_METRICS, barPercent, formatCount, formatRate, formatWeek, parseWeeks, summarize } from './metric-rules';

const week = (weekStart: string, complete: boolean, overrides: Partial<WeekFigures> = {}): WeekFigures => ({
  weekStart,
  complete,
  invitationsSent: 12,
  sessionsCompleted: 6,
  minutesExchanged: 360,
  activeMembers: 20,
  newMembers: 5,
  eventReservations: 9,
  eventsHeld: 2,
  seatsOffered: 16,
  seatsFilled: 9,
  fillRate: 0.563,
  ...overrides,
});

describe('metric rules', () => {
  it('reads the week count from the URL and falls back to 8', () => {
    expect(parseWeeks('12')).toBe(12);
    expect(parseWeeks('26')).toBe(26);
    expect(parseWeeks('0')).toBe(8);
    expect(parseWeeks('27')).toBe(8);
    expect(parseWeeks('4e1')).toBe(8);
    expect(parseWeeks(undefined)).toBe(8);
  });

  it('shows withheld figures as withheld, never as zero', () => {
    expect(formatCount(null)).toBe('Withheld');
    expect(formatCount(0)).toBe('0');
    expect(formatCount(1234)).toBe('1,234');
    expect(formatRate(0.563)).toBe('56 %');
    expect(formatRate(null, 'Withheld')).toBe('Withheld');
    expect(formatWeek('2026-12-14')).toBe('14 Dec 2026');
  });

  it('picks the last complete week and the newest settled cohort', () => {
    const report: CommunityReport = {
      policy: 'community-metrics.v1',
      minimumGroupSize: 5,
      generatedAt: '2026-12-15T10:00:00Z',
      weeks: [
        week('2026-11-30', true),
        week('2026-12-07', true, { newMembers: null, sessionsCompleted: null, minutesExchanged: null }),
        week('2026-12-14', false),
      ],
      retention: [
        { weekStart: '2026-10-26', settled: true, members: 8, returned: 5, rate: 0.625 },
        { weekStart: '2026-11-02', settled: true, members: null, returned: null, rate: null },
        { weekStart: '2026-11-30', settled: false, members: 6, returned: null, rate: null },
      ],
    };
    const summary = summarize(report);
    expect(summary.week?.weekStart).toBe('2026-12-07');
    expect(summary.cohort?.weekStart).toBe('2026-10-26');
    expect(summary.withheldCells).toBe(3);
  });

  it('scales bars against the largest reported value', () => {
    expect(barPercent(10, [10, 20, null])).toBe(50);
    expect(barPercent(null, [10, 20])).toBe(0);
    expect(barPercent(0, [0, null])).toBe(0);
  });

  it('defines every weekly figure the API sends', () => {
    const keys = WEEK_METRICS.map((metric) => metric.key).sort();
    const sample = Object.keys(week('2026-12-14', true))
      .filter((key) => key !== 'weekStart' && key !== 'complete')
      .sort();
    expect(keys).toEqual(sample as typeof keys);
  });
});
