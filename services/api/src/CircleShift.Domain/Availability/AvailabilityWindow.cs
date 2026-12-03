using CircleShift.Domain.Members;

namespace CircleShift.Domain.Availability;

/// <summary>
/// One weekly window when a member can hold sessions, in the member's own
/// wall-clock time: a weekday plus start and end minutes after local midnight
/// (end 1440 = midnight at the end of the day) and the IANA zone those times
/// belong to. Windows stay inside one day and use quarter-hour steps.
/// </summary>
public sealed class AvailabilityWindow
{
    public const int MinutesPerDay = 1440;
    public const int Step = 15;
    public const int MaxWindowsPerMember = 28;

    private AvailabilityWindow()
    {
    }

    public Guid Id { get; private set; }

    public Guid MemberId { get; private set; }

    public DayOfWeek Day { get; private set; }

    /// <summary>Minutes after local midnight, 0–1425.</summary>
    public int StartMinute { get; private set; }

    /// <summary>Minutes after local midnight, 15–1440; always after <see cref="StartMinute"/>.</summary>
    public int EndMinute { get; private set; }

    public string TimeZoneId { get; private set; } = string.Empty;

    /// <summary>
    /// Checks a member's full weekly set and returns it as windows sorted by
    /// day (Monday first) and start. Windows on the same day may touch but not
    /// overlap.
    /// </summary>
    public static IReadOnlyList<AvailabilityWindow> WeeklySet(Guid memberId, string? timeZoneId, IEnumerable<WindowTimes> windows)
    {
        if (memberId == Guid.Empty)
        {
            throw new DomainException("availability.member_required", "A member is required.");
        }

        var zone = TimeZones.RequireIana(timeZoneId);
        var list = windows.ToList();
        if (list.Count > MaxWindowsPerMember)
        {
            throw new DomainException("availability.too_many_windows", $"Use at most {MaxWindowsPerMember} weekly windows.");
        }

        foreach (var window in list)
        {
            if (!Enum.IsDefined(window.Day))
            {
                throw new DomainException("availability.day_invalid", "Unknown weekday.");
            }

            if (window.StartMinute is < 0 or >= MinutesPerDay
                || window.EndMinute is <= 0 or > MinutesPerDay
                || window.StartMinute % Step != 0
                || window.EndMinute % Step != 0)
            {
                throw new DomainException("availability.time_invalid", $"Use times between 00:00 and 24:00 in {Step}-minute steps.");
            }

            if (window.EndMinute <= window.StartMinute)
            {
                throw new DomainException("availability.window_empty", "A window has to end after it starts, on the same day.");
            }
        }

        var sorted = list
            .OrderBy(window => MondayFirst(window.Day))
            .ThenBy(window => window.StartMinute)
            .ToList();
        for (var index = 1; index < sorted.Count; index++)
        {
            if (sorted[index].Day == sorted[index - 1].Day && sorted[index].StartMinute < sorted[index - 1].EndMinute)
            {
                throw new DomainException("availability.overlap", "Windows on the same day cannot overlap.");
            }
        }

        return [.. sorted.Select(window => new AvailabilityWindow
        {
            Id = Guid.NewGuid(),
            MemberId = memberId,
            Day = window.Day,
            StartMinute = window.StartMinute,
            EndMinute = window.EndMinute,
            TimeZoneId = zone,
        })];
    }

    public WindowTimes Times => new(Day, StartMinute, EndMinute);

    /// <summary>0 for Monday … 6 for Sunday.</summary>
    public static int MondayFirst(DayOfWeek day) => ((int)day + 6) % 7;
}

/// <summary>A weekday and start/end minutes after local midnight.</summary>
public sealed record WindowTimes(DayOfWeek Day, int StartMinute, int EndMinute);
