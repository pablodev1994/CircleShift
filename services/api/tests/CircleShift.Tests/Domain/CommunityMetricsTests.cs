using CircleShift.Domain;
using CircleShift.Domain.Metrics;

namespace CircleShift.Tests.Domain;

public sealed class CommunityMetricsTests
{
    // A Wednesday; its week starts on Monday 2026-12-14.
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ThisWeek = new(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("2026-12-14T00:00:00+00:00", "2026-12-14")]
    [InlineData("2026-12-20T23:59:59+00:00", "2026-12-14")]
    [InlineData("2026-12-21T00:30:00+01:00", "2026-12-14")]
    [InlineData("2026-12-21T00:00:00+00:00", "2026-12-21")]
    public void Weeks_start_on_monday_utc(string at, string monday) =>
        Assert.Equal(DateTimeOffset.Parse(monday + "T00:00:00+00:00", System.Globalization.CultureInfo.InvariantCulture),
            CommunityMetrics.WeekStart(DateTimeOffset.Parse(at, System.Globalization.CultureInfo.InvariantCulture)));

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, null)]
    [InlineData(4, null)]
    [InlineData(5, 5)]
    public void Small_counts_are_withheld_but_zero_is_shown(int count, int? shown) =>
        Assert.Equal(shown, CommunityMetrics.Withhold(count));

    [Fact]
    public void Weekly_figures_count_activity_sessions_and_seats_inside_each_week()
    {
        var members = Members(6);
        var lastWeek = ThisWeek.AddDays(-7);
        var inputs = new CommunityInputs(
            [.. members.Select(member => new MemberActivity(member, lastWeek.AddDays(1))), new MemberActivity(members[0], ThisWeek.AddHours(1))],
            [.. Enumerable.Repeat(lastWeek.AddDays(2), 6)],
            [.. Enumerable.Range(0, 5).Select(_ => new CompletedSessionFact(lastWeek.AddDays(3), 60)), new CompletedSessionFact(ThisWeek.AddHours(2), 45)],
            [.. Enumerable.Repeat(lastWeek.AddDays(4), 5)],
            [new EventFact(lastWeek.AddDays(5), 10, 5, false), new EventFact(lastWeek.AddDays(5), 8, 0, true), new EventFact(ThisWeek.AddDays(1), 6, 2, false)]);

        var report = CommunityMetrics.Compute(inputs, 2, Now);

        Assert.Equal(("community-metrics.v1", 5, Now), (report.Policy, report.MinimumGroupSize, report.GeneratedAt));
        var (previous, current) = (report.Weeks[0], report.Weeks[1]);
        Assert.Equal((new DateOnly(2026, 12, 7), true), (previous.WeekStart, previous.Complete));
        Assert.Equal((6, 5, 300, 6, 6, 5), (previous.InvitationsSent, previous.SessionsCompleted, previous.MinutesExchanged, previous.ActiveMembers, previous.NewMembers, previous.EventReservations));
        // The cancelled event is left out of the seat figures.
        Assert.Equal((1, 10, 5, 0.5), (previous.EventsHeld, previous.SeatsOffered, previous.SeatsFilled, previous.FillRate));

        Assert.Equal((new DateOnly(2026, 12, 14), false), (current.WeekStart, current.Complete));
        // One session, one active member, two seats: all too small to show.
        Assert.Equal(((int?)0, (int?)null, (int?)null, (int?)null, (int?)0), (current.InvitationsSent, current.SessionsCompleted, current.MinutesExchanged, current.ActiveMembers, current.NewMembers));
        Assert.Equal((1, 6, (int?)null, (double?)null), (current.EventsHeld, current.SeatsOffered, current.SeatsFilled, current.FillRate));
    }

    [Fact]
    public void Future_facts_are_ignored()
    {
        var members = Members(5);
        var inputs = new CommunityInputs(
            [.. members.Select(member => new MemberActivity(member, Now.AddHours(1)))],
            [.. Enumerable.Repeat(Now.AddHours(1), 5)],
            [],
            [],
            [new EventFact(Now.AddDays(2), 10, 5, false)]);

        var week = Assert.Single(CommunityMetrics.Compute(inputs, 1, Now).Weeks);

        Assert.Equal((0, 0, 0), (week.ActiveMembers, week.InvitationsSent, week.EventsHeld));
    }

    [Fact]
    public void Retention_counts_cohort_members_active_again_within_four_weeks_once_the_cohort_settled()
    {
        var cohort = ThisWeek.AddDays(-7 * 6);
        var members = Members(10);
        var activity = members.Select(member => new MemberActivity(member, cohort.AddDays(2))).ToList();

        // Six come back within four weeks (one twice), one only in the fifth week, one in their first week again.
        activity.AddRange(members.Take(6).Select((member, index) => new MemberActivity(member, cohort.AddDays(7 * (1 + (index % 4))))));
        activity.Add(new MemberActivity(members[0], cohort.AddDays(14)));
        activity.Add(new MemberActivity(members[6], cohort.AddDays(7 * 5)));
        activity.Add(new MemberActivity(members[7], cohort.AddDays(3)));

        // Two newcomers last week: too few to show and not settled yet.
        activity.Add(new MemberActivity(Guid.NewGuid(), ThisWeek.AddDays(-5)));
        activity.Add(new MemberActivity(Guid.NewGuid(), ThisWeek.AddDays(-4)));

        var report = CommunityMetrics.Compute(new CommunityInputs(activity, [], [], [], []), 7, Now);

        var first = report.Retention[0];
        Assert.Equal((new DateOnly(2026, 11, 2), true, 10, 6, 0.6), (first.WeekStart, first.Settled, first.Members, first.Returned, first.Rate));
        Assert.All(report.Retention.Skip(1).Take(4), empty => Assert.Equal(0, empty.Members));
        Assert.Equal((true, (int?)0), (report.Retention[1].Settled, report.Retention[1].Returned));
        Assert.Equal((false, (int?)null), (report.Retention[2].Settled, report.Retention[2].Returned));
        var recent = report.Retention[^2];
        Assert.Equal((false, (int?)null, (int?)null, (double?)null), (recent.Settled, recent.Members, recent.Returned, recent.Rate));
    }

    [Fact]
    public void A_settled_cohort_with_few_returns_withholds_them()
    {
        var cohort = ThisWeek.AddDays(-7 * 6);
        var members = Members(7);
        var activity = members.Select(member => new MemberActivity(member, cohort)).ToList();
        activity.Add(new MemberActivity(members[0], cohort.AddDays(8)));

        var retention = CommunityMetrics.Compute(new CommunityInputs(activity, [], [], [], []), 7, Now).Retention[0];

        Assert.Equal((7, (int?)null, (double?)null), (retention.Members, retention.Returned, retention.Rate));
    }

    [Fact]
    public void New_members_use_their_first_week_even_before_the_window()
    {
        var members = Members(5);
        var activity = members.Select(member => new MemberActivity(member, ThisWeek.AddDays(-30))).ToList();
        activity.AddRange(members.Select(member => new MemberActivity(member, ThisWeek.AddHours(3))));

        var week = Assert.Single(CommunityMetrics.Compute(new CommunityInputs(activity, [], [], [], []), 1, Now).Weeks);

        Assert.Equal((5, 0), (week.ActiveMembers, week.NewMembers));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(27)]
    public void The_window_is_one_to_twenty_six_weeks(int weeks) =>
        Assert.Equal("metrics.weeks_invalid", Assert.Throws<DomainException>(() =>
            CommunityMetrics.Compute(new CommunityInputs([], [], [], [], []), weeks, Now)).Code);

    private static List<Guid> Members(int count) => [.. Enumerable.Range(0, count).Select(_ => Guid.NewGuid())];
}
