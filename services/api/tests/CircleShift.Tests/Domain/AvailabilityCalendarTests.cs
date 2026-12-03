using CircleShift.Domain;
using CircleShift.Domain.Availability;

namespace CircleShift.Tests.Domain;

public sealed class AvailabilityCalendarTests
{
    private static readonly Guid MemberId = Guid.Parse("5b7f1f8e-2d4c-4c47-9a0e-0d2f6c1f7a01");

    [Fact]
    public void A_weekly_set_is_sorted_monday_first_and_keeps_the_zone()
    {
        var set = AvailabilityWindow.WeeklySet(MemberId, " Europe/Madrid ", [
            new WindowTimes(DayOfWeek.Sunday, 600, 720),
            new WindowTimes(DayOfWeek.Monday, 1080, 1260),
            new WindowTimes(DayOfWeek.Monday, 480, 600),
        ]);

        Assert.Equal(
            [(DayOfWeek.Monday, 480), (DayOfWeek.Monday, 1080), (DayOfWeek.Sunday, 600)],
            set.Select(window => (window.Day, window.StartMinute)));
        Assert.All(set, window => Assert.Equal("Europe/Madrid", window.TimeZoneId));
    }

    [Theory]
    [InlineData(600, 600, "availability.window_empty")]
    [InlineData(720, 600, "availability.window_empty")]
    [InlineData(605, 720, "availability.time_invalid")]
    [InlineData(-15, 60, "availability.time_invalid")]
    [InlineData(1380, 1455, "availability.time_invalid")]
    public void Windows_need_quarter_hours_inside_one_day(int start, int end, string code)
    {
        var error = Assert.Throws<DomainException>(() =>
            AvailabilityWindow.WeeklySet(MemberId, "Europe/Madrid", [new WindowTimes(DayOfWeek.Monday, start, end)]));
        Assert.Equal(code, error.Code);
    }

    [Fact]
    public void Overlapping_windows_on_one_day_are_refused_but_touching_ones_are_fine()
    {
        var overlap = Assert.Throws<DomainException>(() => AvailabilityWindow.WeeklySet(MemberId, "Europe/Madrid", [
            new WindowTimes(DayOfWeek.Monday, 600, 720),
            new WindowTimes(DayOfWeek.Monday, 705, 810),
        ]));
        Assert.Equal("availability.overlap", overlap.Code);

        var touching = AvailabilityWindow.WeeklySet(MemberId, "Europe/Madrid", [
            new WindowTimes(DayOfWeek.Monday, 600, 720),
            new WindowTimes(DayOfWeek.Monday, 720, 780),
            new WindowTimes(DayOfWeek.Tuesday, 600, 720),
        ]);
        Assert.Equal(3, touching.Count);
    }

    [Theory]
    [InlineData("Central European Standard Time")]
    [InlineData("UTC+2")]
    [InlineData("Mars/Olympus")]
    [InlineData("")]
    public void Zones_must_be_iana(string zone)
    {
        var error = Assert.Throws<DomainException>(() => AvailabilityWindow.WeeklySet(MemberId, zone, []));
        Assert.Equal("time_zone.invalid", error.Code);
    }

    [Fact]
    public void At_most_28_windows()
    {
        var windows = Enumerable.Range(0, 29).Select(index => new WindowTimes((DayOfWeek)(index % 7), index / 7 * 60, (index / 7 * 60) + 30));
        Assert.Equal("availability.too_many_windows", Assert.Throws<DomainException>(() => AvailabilityWindow.WeeklySet(MemberId, "UTC", windows)).Code);
    }

    [Fact]
    public void Weekly_windows_become_utc_intervals_in_their_own_zone()
    {
        // Monday 18:00-20:00 in Bogotá (UTC-5, no daylight saving) = 23:00-01:00 UTC.
        var windows = Week("America/Bogota", new WindowTimes(DayOfWeek.Monday, 1080, 1200));

        var intervals = AvailabilityCalendar.Expand(windows, Utc(2026, 12, 7), Utc(2026, 12, 21));

        Assert.Equal(
            [(Utc(2026, 12, 7, 23), Utc(2026, 12, 8, 1)), (Utc(2026, 12, 14, 23), Utc(2026, 12, 15, 1))],
            intervals.Select(interval => (interval.Start, interval.End)));
        Assert.All(intervals, interval => Assert.False(interval.ClockChange));
    }

    [Fact]
    public void Windows_are_clipped_to_the_range_and_neighbours_merge()
    {
        var windows = Week(
            "UTC",
            new WindowTimes(DayOfWeek.Monday, 1320, 1440),
            new WindowTimes(DayOfWeek.Tuesday, 0, 120));

        var intervals = AvailabilityCalendar.Expand(windows, Utc(2026, 12, 7, 23), Utc(2026, 12, 8, 1));

        var merged = Assert.Single(intervals);
        Assert.Equal((Utc(2026, 12, 7, 23), Utc(2026, 12, 8, 1)), (merged.Start, merged.End));
    }

    [Fact]
    public void Spring_forward_gap_moves_the_start_to_the_jump_and_is_flagged()
    {
        // Madrid, Sunday 29 March 2026: 02:00 CET jumps to 03:00 CEST (01:00 UTC).
        var windows = Week("Europe/Madrid", new WindowTimes(DayOfWeek.Sunday, 150, 270)); // 02:30-04:30

        var interval = Assert.Single(AvailabilityCalendar.Expand(windows, Utc(2026, 3, 28), Utc(2026, 3, 30)));

        // 03:00 CEST = 01:00 UTC; 04:30 CEST = 02:30 UTC. Only 90 real minutes exist.
        Assert.Equal((Utc(2026, 3, 29, 1), Utc(2026, 3, 29, 2, 30)), (interval.Start, interval.End));
        Assert.True(interval.ClockChange);
    }

    [Fact]
    public void Fall_back_repeat_covers_both_occurrences_and_is_flagged()
    {
        // Madrid, Sunday 25 October 2026: 03:00 CEST goes back to 02:00 CET (01:00 UTC).
        var windows = Week("Europe/Madrid", new WindowTimes(DayOfWeek.Sunday, 120, 180)); // 02:00-03:00 happens twice

        var interval = Assert.Single(AvailabilityCalendar.Expand(windows, Utc(2026, 10, 24), Utc(2026, 10, 26)));

        // The first 02:00 (CEST) is 00:00 UTC; 03:00 CET, after the repeat, is 02:00 UTC.
        Assert.Equal((Utc(2026, 10, 25, 0), Utc(2026, 10, 25, 2)), (interval.Start, interval.End));
        Assert.True(interval.ClockChange);
    }

    [Fact]
    public void A_window_across_the_change_keeps_its_wall_clock_times_and_is_flagged()
    {
        // 00:00-06:00 local on the spring-forward night is five real hours.
        var windows = Week("Europe/Madrid", new WindowTimes(DayOfWeek.Sunday, 0, 360));

        var interval = Assert.Single(AvailabilityCalendar.Expand(windows, Utc(2026, 3, 28), Utc(2026, 3, 30)));

        Assert.Equal((Utc(2026, 3, 28, 23), Utc(2026, 3, 29, 4)), (interval.Start, interval.End));
        Assert.True(interval.ClockChange);

        // The same window a week later is an ordinary six hours.
        var later = Assert.Single(AvailabilityCalendar.Expand(windows, Utc(2026, 4, 4), Utc(2026, 4, 6)));
        Assert.Equal(TimeSpan.FromHours(6), later.End - later.Start);
        Assert.False(later.ClockChange);
    }

    [Fact]
    public void Intersection_of_two_zones_finds_the_shared_hours()
    {
        // Madrid Monday 18:00-21:00 (UTC+1 in December) = 17:00-20:00 UTC.
        // Bogotá Monday 13:30-17:00 (UTC-5) = 18:30-22:00 UTC.
        var madrid = AvailabilityCalendar.Expand(
            Week("Europe/Madrid", new WindowTimes(DayOfWeek.Monday, 1080, 1260)), Utc(2026, 12, 7), Utc(2026, 12, 14));
        var bogota = AvailabilityCalendar.Expand(
            Week("America/Bogota", new WindowTimes(DayOfWeek.Monday, 810, 1020)), Utc(2026, 12, 7), Utc(2026, 12, 14));

        var shared = Assert.Single(AvailabilityCalendar.Intersect(madrid, bogota));

        Assert.Equal((Utc(2026, 12, 7, 18, 30), Utc(2026, 12, 7, 20)), (shared.Start, shared.End));
    }

    [Fact]
    public void Intersection_handles_touching_disjoint_and_nested_intervals()
    {
        var first = new[]
        {
            Interval(Utc(2026, 12, 7, 8), Utc(2026, 12, 7, 10)),
            Interval(Utc(2026, 12, 7, 12), Utc(2026, 12, 7, 18)),
        };
        var second = new[]
        {
            Interval(Utc(2026, 12, 7, 10), Utc(2026, 12, 7, 11)), // touches the first one only
            Interval(Utc(2026, 12, 7, 13), Utc(2026, 12, 7, 14)), // nested
            Interval(Utc(2026, 12, 7, 17), Utc(2026, 12, 7, 20)), // overhangs
        };

        var shared = AvailabilityCalendar.Intersect(first, second);

        Assert.Equal(
            [(Utc(2026, 12, 7, 13), Utc(2026, 12, 7, 14)), (Utc(2026, 12, 7, 17), Utc(2026, 12, 7, 18))],
            shared.Select(interval => (interval.Start, interval.End)));
        Assert.Empty(AvailabilityCalendar.Intersect(first, []));
    }

    [Fact]
    public void Slots_start_on_quarter_hours_after_the_notice_and_spread_over_intervals()
    {
        var shared = new[]
        {
            Interval(Utc(2026, 12, 7, 9), Utc(2026, 12, 7, 17)),
            Interval(Utc(2026, 12, 8, 9), Utc(2026, 12, 8, 10)),
        };

        var slots = AvailabilityCalendar.SuggestSlots(shared, 45, Utc(2026, 12, 7, 9, 7), limit: 10);

        Assert.Equal(
            [Utc(2026, 12, 7, 9, 15), Utc(2026, 12, 7, 10), Utc(2026, 12, 7, 10, 45), Utc(2026, 12, 8, 9)],
            slots.Select(slot => slot.Start));
        Assert.All(slots, slot => Assert.Equal(TimeSpan.FromMinutes(45), slot.End - slot.Start));
    }

    [Fact]
    public void Slots_never_overrun_the_shared_interval_and_respect_the_limit()
    {
        var shared = new[] { Interval(Utc(2026, 12, 7, 9), Utc(2026, 12, 7, 9, 50)) };
        Assert.Empty(AvailabilityCalendar.SuggestSlots(shared, 60, Utc(2026, 12, 1), limit: 5));

        var wide = Enumerable.Range(0, 5).Select(day => Interval(Utc(2026, 12, 7 + day, 9), Utc(2026, 12, 7 + day, 17))).ToArray();
        Assert.Equal(4, AvailabilityCalendar.SuggestSlots(wide, 30, Utc(2026, 12, 1), limit: 4).Count);
    }

    [Fact]
    public void Half_hour_zones_get_quarter_hour_slots_in_local_time_too()
    {
        // Kolkata is UTC+5:30: 19:00-21:00 local = 13:30-15:30 UTC.
        var kolkata = Week("Asia/Kolkata", new WindowTimes(DayOfWeek.Wednesday, 1140, 1260));
        var range = AvailabilityCalendar.Expand(kolkata, Utc(2026, 12, 7), Utc(2026, 12, 14));

        var slots = AvailabilityCalendar.SuggestSlots(range, 60, Utc(2026, 12, 7), limit: 5);

        var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
        Assert.Equal(
            ["19:00", "20:00"],
            slots.Select(slot => TimeZoneInfo.ConvertTime(slot.Start, zone).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)));
    }

    private static IReadOnlyList<AvailabilityWindow> Week(string zone, params WindowTimes[] windows) =>
        AvailabilityWindow.WeeklySet(MemberId, zone, windows);

    private static AvailabilityInterval Interval(DateTimeOffset start, DateTimeOffset end) => new(start, end, false);

    private static DateTimeOffset Utc(int year, int month, int day, int hour = 0, int minute = 0) =>
        new(year, month, day, hour, minute, 0, TimeSpan.Zero);
}
