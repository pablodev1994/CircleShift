namespace CircleShift.Domain.Availability;

/// <summary>
/// Turns weekly wall-clock windows into real (UTC) intervals, intersects two
/// members' intervals and proposes session slots inside the overlap.
/// </summary>
/// <remarks>
/// Daylight-saving rules, applied per window and never guessed from a fixed
/// offset:
/// <list type="bullet">
/// <item>A window edge inside a spring-forward gap (a local time that does not
/// exist) moves to the moment the clocks jump, so the window covers exactly
/// the local times that exist.</item>
/// <item>A window edge inside a fall-back repeat (a local time that happens
/// twice) takes the first occurrence for the start and the second for the
/// end, so the window covers every moment whose local time is inside it.</item>
/// <item>Intervals touched by either case, or whose offset differs between
/// start and end, are marked <see cref="AvailabilityInterval.ClockChange"/>
/// so clients can warn both members.</item>
/// </list>
/// </remarks>
public static class AvailabilityCalendar
{
    /// <summary>Real intervals of the weekly windows that fall inside [<paramref name="from"/>, <paramref name="to"/>), sorted and merged.</summary>
    public static IReadOnlyList<AvailabilityInterval> Expand(
        IEnumerable<AvailabilityWindow> windows,
        DateTimeOffset from,
        DateTimeOffset to)
    {
        var intervals = new List<AvailabilityInterval>();
        if (to <= from)
        {
            return intervals;
        }

        foreach (var group in windows.GroupBy(window => window.TimeZoneId, StringComparer.Ordinal))
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById(group.Key);
            // One extra day on both sides covers windows that started the
            // local day before (zones ahead of UTC) or end the day after.
            var firstDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(from, zone).DateTime).AddDays(-1);
            var lastDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(to, zone).DateTime).AddDays(1);
            var byDay = group.ToLookup(window => window.Day);

            for (var day = firstDay; day <= lastDay; day = day.AddDays(1))
            {
                foreach (var window in byDay[day.DayOfWeek])
                {
                    var midnight = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
                    var (start, startShifted, startOffset) = ToInstant(midnight.AddMinutes(window.StartMinute), zone, firstOccurrence: true);
                    var (end, endShifted, endOffset) = ToInstant(midnight.AddMinutes(window.EndMinute), zone, firstOccurrence: false);
                    var clipped = Clip(start, end, from, to);
                    if (clipped is { } range)
                    {
                        intervals.Add(new AvailabilityInterval(
                            range.Start,
                            range.End,
                            startShifted || endShifted || startOffset != endOffset));
                    }
                }
            }
        }

        return Merge(intervals);
    }

    /// <summary>The moments both members are available. Both lists must be sorted and merged (as <see cref="Expand"/> returns them).</summary>
    public static IReadOnlyList<AvailabilityInterval> Intersect(
        IReadOnlyList<AvailabilityInterval> first,
        IReadOnlyList<AvailabilityInterval> second)
    {
        var result = new List<AvailabilityInterval>();
        int i = 0, j = 0;
        while (i < first.Count && j < second.Count)
        {
            var start = Max(first[i].Start, second[j].Start);
            var end = Min(first[i].End, second[j].End);
            if (start < end)
            {
                result.Add(new AvailabilityInterval(start, end, first[i].ClockChange || second[j].ClockChange));
            }

            if (first[i].End <= second[j].End)
            {
                i++;
            }
            else
            {
                j++;
            }
        }

        return result;
    }

    /// <summary>
    /// Tentative slots of <paramref name="sessionMinutes"/> inside the shared
    /// intervals: starts on UTC quarter hours (which are quarter hours in every
    /// IANA zone), no earlier than <paramref name="earliestStart"/>, earliest
    /// first, at most <paramref name="perInterval"/> per interval so the
    /// suggestions spread over several days.
    /// </summary>
    public static IReadOnlyList<AvailabilityInterval> SuggestSlots(
        IReadOnlyList<AvailabilityInterval> shared,
        int sessionMinutes,
        DateTimeOffset earliestStart,
        int limit,
        int perInterval = 3)
    {
        if (sessionMinutes <= 0 || limit <= 0)
        {
            return [];
        }

        var length = TimeSpan.FromMinutes(sessionMinutes);
        var slots = new List<AvailabilityInterval>();
        foreach (var interval in shared)
        {
            var start = CeilingToStep(Max(interval.Start, earliestStart));
            for (var taken = 0; taken < perInterval && start + length <= interval.End; taken++)
            {
                slots.Add(new AvailabilityInterval(start, start + length, interval.ClockChange));
                if (slots.Count == limit)
                {
                    return slots;
                }

                start += length;
            }
        }

        return slots;
    }

    /// <summary>
    /// The real moment of a wall-clock time in <paramref name="zone"/>, whether
    /// the clock change rules above moved it, and the offset used.
    /// </summary>
    public static (DateTimeOffset Instant, bool Shifted, TimeSpan Offset) ToInstant(DateTime local, TimeZoneInfo zone, bool firstOccurrence)
    {
        if (zone.IsInvalidTime(local))
        {
            // Inside a gap: the first local time after it is when the clocks jumped.
            var after = local;
            var guard = 0;
            do
            {
                after = after.AddMinutes(1);
            }
            while (zone.IsInvalidTime(after) && ++guard < MinutesPerDayGuard);

            var jumped = zone.GetUtcOffset(after);
            return (new DateTimeOffset(after, jumped).ToUniversalTime(), true, jumped);
        }

        if (zone.IsAmbiguousTime(local))
        {
            var offsets = zone.GetAmbiguousTimeOffsets(local);
            // The larger offset is the earlier moment (before the clocks went back).
            var offset = firstOccurrence ? offsets.Max() : offsets.Min();
            return (new DateTimeOffset(local, offset).ToUniversalTime(), true, offset);
        }

        var regular = zone.GetUtcOffset(local);
        return (new DateTimeOffset(local, regular).ToUniversalTime(), false, regular);
    }

    private const int MinutesPerDayGuard = 1440;

    private static (DateTimeOffset Start, DateTimeOffset End)? Clip(DateTimeOffset start, DateTimeOffset end, DateTimeOffset from, DateTimeOffset to)
    {
        var clippedStart = Max(start, from);
        var clippedEnd = Min(end, to);
        return clippedStart < clippedEnd ? (clippedStart, clippedEnd) : null;
    }

    private static List<AvailabilityInterval> Merge(List<AvailabilityInterval> intervals)
    {
        intervals.Sort((left, right) => left.Start.CompareTo(right.Start));
        var merged = new List<AvailabilityInterval>();
        foreach (var interval in intervals)
        {
            if (merged.Count > 0 && interval.Start <= merged[^1].End)
            {
                var last = merged[^1];
                merged[^1] = new AvailabilityInterval(last.Start, Max(last.End, interval.End), last.ClockChange || interval.ClockChange);
            }
            else
            {
                merged.Add(interval);
            }
        }

        return merged;
    }

    private static DateTimeOffset CeilingToStep(DateTimeOffset instant)
    {
        var step = TimeSpan.FromMinutes(AvailabilityWindow.Step).Ticks;
        var utc = instant.UtcTicks;
        var remainder = utc % step;
        return new DateTimeOffset(remainder == 0 ? utc : utc - remainder + step, TimeSpan.Zero);
    }

    private static DateTimeOffset Max(DateTimeOffset left, DateTimeOffset right) => left >= right ? left : right;

    private static DateTimeOffset Min(DateTimeOffset left, DateTimeOffset right) => left <= right ? left : right;
}

/// <summary>A real time range [Start, End) in UTC; <see cref="ClockChange"/> marks ranges touched by a daylight-saving change.</summary>
public sealed record AvailabilityInterval(DateTimeOffset Start, DateTimeOffset End, bool ClockChange);
