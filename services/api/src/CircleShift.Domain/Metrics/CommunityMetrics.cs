namespace CircleShift.Domain.Metrics;

/// <summary>
/// Aggregate exchange, circle and retention figures per UTC week (Monday to
/// Sunday) under policy <see cref="PolicyVersion"/>. Member ids go in only to
/// count distinct people; nothing in the report names or identifies anyone.
/// Any count from 1 to <see cref="MinimumGroupSize"/> − 1 is withheld
/// (<c>null</c>), and so is every figure derived from it, because a small
/// group can point at a person.
/// </summary>
public static class CommunityMetrics
{
    public const string PolicyVersion = "community-metrics.v1";
    public const int MinimumGroupSize = 5;
    public const int MinWeeks = 1;
    public const int MaxWeeks = 26;
    public const int DefaultWeeks = 8;

    /// <summary>A cohort member counts as retained when active again within this many weeks after their first week.</summary>
    public const int RetentionWeeks = 4;

    public static CommunityReport Compute(CommunityInputs inputs, int weeks, DateTimeOffset now)
    {
        if (weeks is < MinWeeks or > MaxWeeks)
        {
            throw new DomainException("metrics.weeks_invalid", $"Ask for {MinWeeks} to {MaxWeeks} weeks.");
        }

        var at = now.ToUniversalTime();
        var currentWeek = WeekStart(at);
        var firstWeek = currentWeek.AddDays(-7 * (weeks - 1));
        var activity = inputs.Activity.Where(item => item.At <= at).ToList();

        var report = new List<WeekFigures>(weeks);
        for (var week = firstWeek; week <= currentWeek; week = week.AddDays(7))
        {
            var end = week.AddDays(7);
            bool In(DateTimeOffset value) => value >= week && value < end && value <= at;

            var sessions = inputs.CompletedSessions.Where(session => In(session.CompletedAt)).ToList();
            var events = inputs.Events.Where(item => !item.Cancelled && In(item.StartAt)).ToList();
            var seatsOffered = events.Sum(item => item.Capacity);
            var seatsFilled = Withhold(events.Sum(item => item.Reserved));
            var completed = Withhold(sessions.Count);

            report.Add(new WeekFigures(
                DateOnly.FromDateTime(week.UtcDateTime),
                Complete: end <= at,
                InvitationsSent: Withhold(inputs.Invitations.Count(invitation => In(invitation))),
                SessionsCompleted: completed,
                MinutesExchanged: completed is null ? null : sessions.Sum(session => session.Minutes),
                ActiveMembers: Withhold(activity.Where(item => In(item.At)).Select(item => item.MemberId).Distinct().Count()),
                NewMembers: Withhold(FirstWeeks(activity).Count(first => first.Value == week)),
                EventReservations: Withhold(inputs.Reservations.Count(reservation => In(reservation))),
                EventsHeld: events.Count,
                SeatsOffered: seatsOffered,
                SeatsFilled: seatsFilled,
                FillRate: seatsFilled is null || seatsOffered == 0 ? null : Math.Round((double)seatsFilled.Value / seatsOffered, 3)));
        }

        return new CommunityReport(PolicyVersion, MinimumGroupSize, at, report, Retention(activity, firstWeek, currentWeek, at));
    }

    /// <summary>The Monday 00:00 UTC that starts the week of <paramref name="at"/>.</summary>
    public static DateTimeOffset WeekStart(DateTimeOffset at)
    {
        var utc = at.ToUniversalTime();
        var daysSinceMonday = ((int)utc.DayOfWeek + 6) % 7;
        return new DateTimeOffset(utc.Date, TimeSpan.Zero).AddDays(-daysSinceMonday);
    }

    /// <summary>Counts of 1 to <see cref="MinimumGroupSize"/> − 1 become <c>null</c>; zero and larger counts stay.</summary>
    public static int? Withhold(int count) => count is > 0 and < MinimumGroupSize ? null : count;

    private static IReadOnlyList<CohortFigures> Retention(
        List<MemberActivity> activity,
        DateTimeOffset firstWeek,
        DateTimeOffset currentWeek,
        DateTimeOffset at)
    {
        var weeksByMember = activity
            .GroupBy(item => item.MemberId)
            .ToDictionary(group => group.Key, group => group.Select(item => WeekStart(item.At)).ToHashSet());
        var firsts = FirstWeeks(activity);

        var cohorts = new List<CohortFigures>();
        for (var week = firstWeek; week <= currentWeek; week = week.AddDays(7))
        {
            var cohort = firsts.Where(first => first.Value == week).Select(first => first.Key).ToList();
            var followUpEnd = week.AddDays(7 * (RetentionWeeks + 1));
            var settled = followUpEnd <= at;
            var size = Withhold(cohort.Count);
            int? returned = null;
            double? rate = null;
            if (settled && size is not null)
            {
                returned = Withhold(cohort.Count(member =>
                    weeksByMember[member].Any(active => active > week && active < followUpEnd)));
                rate = returned is null || cohort.Count == 0 ? null : Math.Round((double)returned.Value / cohort.Count, 3);
            }

            cohorts.Add(new CohortFigures(DateOnly.FromDateTime(week.UtcDateTime), settled, size, returned, rate));
        }

        return cohorts;
    }

    private static Dictionary<Guid, DateTimeOffset> FirstWeeks(List<MemberActivity> activity) =>
        activity
            .GroupBy(item => item.MemberId)
            .ToDictionary(group => group.Key, group => WeekStart(group.Min(item => item.At)));
}

/// <summary>Something a member did that counts as taking part: inviting, answering, finishing a session or reserving a seat.</summary>
public sealed record MemberActivity(Guid MemberId, DateTimeOffset At);

public sealed record CompletedSessionFact(DateTimeOffset CompletedAt, int Minutes);

public sealed record EventFact(DateTimeOffset StartAt, int Capacity, int Reserved, bool Cancelled);

public sealed record CommunityInputs(
    IReadOnlyList<MemberActivity> Activity,
    IReadOnlyList<DateTimeOffset> Invitations,
    IReadOnlyList<CompletedSessionFact> CompletedSessions,
    IReadOnlyList<DateTimeOffset> Reservations,
    IReadOnlyList<EventFact> Events);

/// <param name="Complete">False for the week still running.</param>
/// <param name="SeatsFilled">Active reservations of the week's events (cancelled events left out).</param>
public sealed record WeekFigures(
    DateOnly WeekStart,
    bool Complete,
    int? InvitationsSent,
    int? SessionsCompleted,
    int? MinutesExchanged,
    int? ActiveMembers,
    int? NewMembers,
    int? EventReservations,
    int EventsHeld,
    int SeatsOffered,
    int? SeatsFilled,
    double? FillRate);

/// <param name="Settled">True once the cohort's follow-up weeks are over; until then nothing is reported as returned.</param>
public sealed record CohortFigures(DateOnly WeekStart, bool Settled, int? Members, int? Returned, double? Rate);

public sealed record CommunityReport(
    string Policy,
    int MinimumGroupSize,
    DateTimeOffset GeneratedAt,
    IReadOnlyList<WeekFigures> Weeks,
    IReadOnlyList<CohortFigures> Retention);
