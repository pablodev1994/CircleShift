using CircleShift.Domain;
using CircleShift.Domain.Circles;
using CircleShift.Domain.Skills;

namespace CircleShift.Tests.Domain;

public sealed class CircleTests
{
    private static readonly Guid Organizer = Guid.Parse("0c1c1e00-0000-4000-8000-000000000001");
    private static readonly Guid Ana = Guid.Parse("0c1c1e00-0000-4000-8000-000000000002");
    private static readonly Guid Ben = Guid.Parse("0c1c1e00-0000-4000-8000-000000000003");
    private static readonly Guid Cleo = Guid.Parse("0c1c1e00-0000-4000-8000-000000000004");
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 10, 7, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Start = new(2026, 12, 18, 17, 45, 0, TimeSpan.Zero);

    [Fact]
    public void Creating_a_circle_trims_the_name_and_makes_the_organizer_its_first_member()
    {
        var (circle, organizer) = Circle.Create(Guid.NewGuid(), Organizer, "  Spanish Tables  ", SkillCategory.Languages, " Weekly chats ", Now);

        Assert.Equal(("Spanish Tables", "spanish tables", "Weekly chats"), (circle.Name, circle.NameKey, circle.Description));
        Assert.Equal((circle.Id, Organizer, CircleRole.Organizer, true), (organizer.CircleId, organizer.MemberId, organizer.Role, organizer.IsActive));
    }

    [Theory]
    [InlineData("ab")]
    [InlineData("   ")]
    [InlineData("Tab\there")]
    public void Names_must_be_readable(string name)
    {
        var error = Assert.Throws<DomainException>(() => Circle.Create(Guid.NewGuid(), Organizer, name, SkillCategory.Home, null, Now));
        Assert.Equal("circle.name_invalid", error.Code);
    }

    [Fact]
    public void Topics_and_descriptions_are_checked()
    {
        Assert.Equal("circle.topic_invalid", Assert.Throws<DomainException>(() =>
            Circle.Create(Guid.NewGuid(), Organizer, "Name", (SkillCategory)99, null, Now)).Code);
        Assert.Equal("circle.description_invalid", Assert.Throws<DomainException>(() =>
            Circle.Create(Guid.NewGuid(), Organizer, "Name", SkillCategory.Home, new string('x', Circle.DescriptionMaxLength + 1), Now)).Code);
    }

    [Fact]
    public void Joining_twice_changes_nothing_and_a_former_member_comes_back_on_the_same_row()
    {
        var (circle, _) = Circle.Create(Guid.NewGuid(), Organizer, "Bike repair", SkillCategory.Home, null, Now);
        var membership = circle.Join(Ana, null, Now)!;
        Assert.Equal((CircleRole.Member, Now), (membership.Role, membership.JoinedAt));
        Assert.Null(circle.Join(Ana, membership, Now.AddMinutes(1)));

        Assert.True(circle.Leave(membership, Now.AddDays(1)));
        Assert.False(circle.Leave(membership, Now.AddDays(2)));
        Assert.False(membership.IsActive);

        Assert.Same(membership, circle.Join(Ana, membership, Now.AddDays(3)));
        Assert.Equal((true, Now.AddDays(3)), (membership.IsActive, membership.JoinedAt));
    }

    [Fact]
    public void The_organizer_cannot_leave()
    {
        var (circle, organizer) = Circle.Create(Guid.NewGuid(), Organizer, "Bike repair", SkillCategory.Home, null, Now);

        Assert.Equal("circle.organizer_cannot_leave", Assert.Throws<DomainException>(() => circle.Leave(organizer, Now)).Code);
    }

    [Fact]
    public void Only_the_organizer_schedules_and_the_event_must_fit_the_rules()
    {
        var circle = NewCircle();
        Assert.Equal("circle.not_organizer", Code(() => Schedule(circle, organizerId: Ana)));
        Assert.Equal("event.minutes_invalid", Code(() => Schedule(circle, minutes: 20)));
        Assert.Equal("event.minutes_invalid", Code(() => Schedule(circle, minutes: 50)));
        Assert.Equal("event.capacity_invalid", Code(() => Schedule(circle, capacity: 1)));
        Assert.Equal("event.capacity_invalid", Code(() => Schedule(circle, capacity: 51)));
        Assert.Equal("event.start_invalid", Code(() => Schedule(circle, start: Start.AddMinutes(5))));
        Assert.Equal("event.start_invalid", Code(() => Schedule(circle, start: new DateTimeOffset(2026, 12, 15, 11, 0, 0, TimeSpan.Zero))));
        Assert.Equal("event.start_invalid", Code(() => Schedule(circle, start: Now.AddDays(91))));
        Assert.Equal("event.title_invalid", Code(() => Schedule(circle, title: "no")));

        var scheduled = Schedule(circle, start: new DateTimeOffset(2026, 12, 18, 18, 45, 0, TimeSpan.FromHours(1)));
        Assert.Equal((Start, Start.AddMinutes(90), 90, 3, 0, 1), (scheduled.StartAt, scheduled.EndAt, scheduled.Minutes, scheduled.SeatsLeft, scheduled.ReservedCount, scheduled.Version));
    }

    [Fact]
    public void Seats_run_out_at_capacity_and_a_seat_given_back_can_be_taken_again()
    {
        var item = Schedule(NewCircle(), capacity: 2);
        var ana = item.Reserve(Ana, null, Now)!;
        Assert.Null(item.Reserve(Ana, ana, Now));
        var ben = item.Reserve(Ben, null, Now)!;
        Assert.Equal((2, 0, 3), (item.ReservedCount, item.SeatsLeft, item.Version));

        Assert.Equal("event.full", Code(() => item.Reserve(Cleo, null, Now)));

        Assert.True(item.Release(ben, Now.AddMinutes(1)));
        Assert.False(item.Release(ben, Now.AddMinutes(2)));
        Assert.NotNull(item.Reserve(Cleo, null, Now.AddMinutes(3)));
        Assert.Equal("event.full", Code(() => item.Reserve(Ben, ben, Now.AddMinutes(4))));
        Assert.Equal((2, 5), (item.ReservedCount, item.Version));
    }

    [Fact]
    public void Seats_are_final_once_the_event_starts_or_is_cancelled()
    {
        var item = Schedule(NewCircle());
        var ana = item.Reserve(Ana, null, Now)!;

        Assert.Equal("event.already_started", Code(() => item.Reserve(Ben, null, Start)));
        Assert.Equal("event.already_started", Code(() => item.Release(ana, Start.AddMinutes(1))));
        Assert.False(item.ReleaseOnLeave(ana, Start.AddMinutes(1)));

        Assert.Equal("event.stale_version", Code(() => item.Cancel(Organizer, Organizer, 1, Now)));
        Assert.Equal("circle.not_organizer", Code(() => item.Cancel(Ana, Organizer, item.Version, Now)));
        item.Cancel(Organizer, Organizer, item.Version, Now);
        Assert.Equal((CircleEventStatus.Cancelled, 0, Now), (item.Status, item.SeatsLeft, item.CancelledAt));
        Assert.Equal("event.cancelled", Code(() => item.Reserve(Ben, null, Now)));
        Assert.Equal("event.cancelled", Code(() => item.Cancel(Organizer, Organizer, item.Version, Now)));
    }

    private static Circle NewCircle() => Circle.Create(Guid.NewGuid(), Organizer, "Bike repair", SkillCategory.Home, null, Now).Circle;

    private static CircleEvent Schedule(
        Circle circle,
        Guid? organizerId = null,
        string title = "Brake tuning jam",
        DateTimeOffset? start = null,
        int minutes = 90,
        int capacity = 3) =>
        CircleEvent.Schedule(Guid.NewGuid(), circle, organizerId ?? Organizer, title, null, start ?? Start, minutes, capacity, Now);

    private static string Code(Action action) => Assert.Throws<DomainException>(action).Code;
}
