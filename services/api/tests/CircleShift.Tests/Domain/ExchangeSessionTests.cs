using CircleShift.Domain;
using CircleShift.Domain.Exchanges;
using CircleShift.Domain.Posts;
using CircleShift.Domain.Sessions;

namespace CircleShift.Tests.Domain;

public sealed class ExchangeSessionTests
{
    private static readonly Guid Author = Guid.Parse("0b3c3f0e-0000-4000-8000-000000000001");
    private static readonly Guid Requester = Guid.Parse("0b3c3f0e-0000-4000-8000-000000000002");
    private static readonly Guid Stranger = Guid.Parse("0b3c3f0e-0000-4000-8000-000000000003");
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Start = new(2026, 12, 9, 15, 30, 0, TimeSpan.Zero);

    [Fact]
    public void Scheduling_an_offer_books_both_members_and_moves_the_exchange_on()
    {
        var exchange = Accepted(PostKind.Offer);

        var (session, scheduled) = ExchangeSession.Schedule(Guid.NewGuid(), exchange, Requester, 2, Start, Now);

        Assert.Equal((Author, Requester), (session.ProviderId, session.LearnerId));
        Assert.Equal((Start, Start.AddMinutes(45), 45), (session.StartAt, session.EndAt, session.Minutes));
        Assert.Equal((SessionStatus.Scheduled, 1, Requester), (session.Status, session.Revision, session.ScheduledById));
        Assert.Equal([Author, Requester], session.Bookings.Select(booking => booking.MemberId));
        Assert.All(session.Bookings, booking => Assert.Equal((Start, Start.AddMinutes(45), true), (booking.StartAt, booking.EndAt, booking.IsActive)));

        Assert.Equal(ExchangeStatus.Scheduled, exchange.Status);
        Assert.Equal(3, exchange.Version);
        Assert.Equal((3, (ExchangeStatus?)ExchangeStatus.Accepted, ExchangeStatus.Scheduled, (Guid?)Requester), (scheduled.Version, scheduled.FromStatus, scheduled.ToStatus, scheduled.ActorId));
    }

    [Fact]
    public void For_a_request_the_requester_teaches_and_the_author_learns()
    {
        var (session, _) = ExchangeSession.Schedule(Guid.NewGuid(), Accepted(PostKind.Request), Author, 2, Start, Now);
        Assert.Equal((Requester, Author), (session.ProviderId, session.LearnerId));
    }

    [Fact]
    public void Times_are_stored_in_utc_whatever_offset_the_caller_sent()
    {
        var bogota = new DateTimeOffset(2026, 12, 9, 10, 30, 0, TimeSpan.FromHours(-5));
        var (session, _) = ExchangeSession.Schedule(Guid.NewGuid(), Accepted(PostKind.Offer), Author, 2, bogota, Now);
        Assert.Equal(TimeSpan.Zero, session.StartAt.Offset);
        Assert.Equal(Start, session.StartAt);
    }

    [Theory]
    [InlineData(10, 0, "session.start_invalid")]
    [InlineData(0, 30, "session.start_invalid")]
    public void Sessions_start_on_quarter_hours(int minute, int second, string code)
    {
        var exchange = Accepted(PostKind.Offer);
        var start = new DateTimeOffset(2026, 12, 9, 15, minute, second, TimeSpan.Zero);
        Assert.Equal(code, Assert.Throws<DomainException>(() => ExchangeSession.Schedule(Guid.NewGuid(), exchange, Author, 2, start, Now)).Code);
        Assert.Equal(ExchangeStatus.Accepted, exchange.Status);
    }

    [Fact]
    public void Sessions_are_booked_12_hours_to_28_days_ahead()
    {
        var exchange = Accepted(PostKind.Offer);
        Assert.Equal("session.too_soon", Assert.Throws<DomainException>(() =>
            ExchangeSession.Schedule(Guid.NewGuid(), exchange, Author, 2, Now.AddHours(11).AddMinutes(45), Now)).Code);
        Assert.Equal("session.too_far", Assert.Throws<DomainException>(() =>
            ExchangeSession.Schedule(Guid.NewGuid(), exchange, Author, 2, Now.AddDays(28).AddMinutes(15), Now)).Code);

        // Both edges are allowed.
        Assert.Equal(Now.AddHours(12), ExchangeSession.Schedule(Guid.NewGuid(), Accepted(PostKind.Offer), Author, 2, Now.AddHours(12), Now).Session.StartAt);
        Assert.Equal(Now.AddDays(28), ExchangeSession.Schedule(Guid.NewGuid(), Accepted(PostKind.Offer), Author, 2, Now.AddDays(28), Now).Session.StartAt);
        Assert.Equal(ExchangeStatus.Accepted, exchange.Status);
    }

    [Fact]
    public void Only_participants_schedule_accepted_exchanges_on_the_version_they_read()
    {
        Assert.Equal("exchange.not_found", Assert.Throws<DomainException>(() =>
            ExchangeSession.Schedule(Guid.NewGuid(), Accepted(PostKind.Offer), Stranger, 2, Start, Now)).Code);
        Assert.Equal("exchange.stale_version", Assert.Throws<DomainException>(() =>
            ExchangeSession.Schedule(Guid.NewGuid(), Accepted(PostKind.Offer), Author, 1, Start, Now)).Code);
        Assert.Equal("exchange.invalid_transition", Assert.Throws<DomainException>(() =>
            ExchangeSession.Schedule(Guid.NewGuid(), Proposed(PostKind.Offer), Author, 1, Start, Now)).Code);

        var exchange = Accepted(PostKind.Offer);
        ExchangeSession.Schedule(Guid.NewGuid(), exchange, Author, 2, Start, Now);
        Assert.Equal("exchange.invalid_transition", Assert.Throws<DomainException>(() =>
            ExchangeSession.Schedule(Guid.NewGuid(), exchange, Author, 3, Start, Now)).Code);
    }

    [Fact]
    public void A_scheduled_exchange_can_be_cancelled_by_either_participant()
    {
        var exchange = Accepted(PostKind.Offer);
        ExchangeSession.Schedule(Guid.NewGuid(), exchange, Author, 2, Start, Now);

        var cancelled = exchange.Cancel(Author, 3, "Ill that week", Now);

        Assert.Equal(ExchangeStatus.Cancelled, exchange.Status);
        Assert.Equal((ExchangeStatus?)ExchangeStatus.Scheduled, cancelled.FromStatus);
        Assert.True(ExchangeStatus.Scheduled.IsOpen());
    }

    [Fact]
    public void Both_participants_confirm_after_the_end_and_the_second_completes_it()
    {
        var session = Scheduled();
        var end = session.EndAt;

        Assert.Equal("session.not_finished", Assert.Throws<DomainException>(() => session.ConfirmCompletion(Author, 1, end.AddMinutes(-1))).Code);

        var first = session.ConfirmCompletion(Author, 1, end);
        Assert.NotNull(first);
        Assert.Equal((SessionStatus.Scheduled, 2, (DateTimeOffset?)null), (session.Status, session.Revision, session.CompletedAt));
        Assert.True(session.HasConfirmed(Author));
        Assert.False(session.HasConfirmed(Requester));

        var second = session.ConfirmCompletion(Requester, 2, end.AddHours(3));
        Assert.NotNull(second);
        Assert.Equal((SessionStatus.Completed, 3, (DateTimeOffset?)end.AddHours(3)), (session.Status, session.Revision, session.CompletedAt));
        Assert.Equal([Author, Requester], session.Confirmations.Select(confirmation => confirmation.MemberId));
    }

    [Fact]
    public void Confirming_again_changes_nothing_even_with_an_old_revision()
    {
        var session = Scheduled();
        Assert.NotNull(session.ConfirmCompletion(Author, 1, session.EndAt));

        Assert.Null(session.ConfirmCompletion(Author, 1, session.EndAt.AddMinutes(5)));
        Assert.Null(session.ConfirmCompletion(Author, 2, session.EndAt.AddMinutes(5)));
        Assert.Single(session.Confirmations);
        Assert.Equal(2, session.Revision);

        session.ConfirmCompletion(Requester, 2, session.EndAt.AddMinutes(10));
        Assert.Null(session.ConfirmCompletion(Requester, 3, session.EndAt.AddMinutes(20)));
        Assert.Equal(SessionStatus.Completed, session.Status);
    }

    [Fact]
    public void Strangers_and_stale_revisions_cannot_confirm()
    {
        var session = Scheduled();
        Assert.Equal("session.not_found", Assert.Throws<DomainException>(() => session.ConfirmCompletion(Stranger, 1, session.EndAt)).Code);

        session.ConfirmCompletion(Author, 1, session.EndAt);
        Assert.Equal("session.stale_revision", Assert.Throws<DomainException>(() => session.ConfirmCompletion(Requester, 1, session.EndAt)).Code);
    }

    [Fact]
    public void Cancelling_before_the_start_releases_both_bookings_and_is_final()
    {
        var session = Scheduled();

        Assert.Equal("session.not_found", Assert.Throws<DomainException>(() => session.Cancel(Stranger, Now)).Code);
        session.Cancel(Requester, Now.AddHours(1));

        Assert.Equal((SessionStatus.Cancelled, 2, (DateTimeOffset?)Now.AddHours(1)), (session.Status, session.Revision, session.CancelledAt));
        Assert.All(session.Bookings, booking => Assert.Equal((false, (DateTimeOffset?)Now.AddHours(1)), (booking.IsActive, booking.ReleasedAt)));
        Assert.False(session.Bookings[0].Overlaps(session.StartAt, session.EndAt));

        Assert.Equal("session.invalid_transition", Assert.Throws<DomainException>(() => session.Cancel(Author, Now.AddHours(2))).Code);
        Assert.Equal("session.invalid_transition", Assert.Throws<DomainException>(() => session.ConfirmCompletion(Author, 2, session.EndAt)).Code);
    }

    [Fact]
    public void A_started_or_completed_session_cannot_be_cancelled()
    {
        var session = Scheduled();
        Assert.Equal("session.already_started", Assert.Throws<DomainException>(() => session.Cancel(Author, session.StartAt)).Code);

        session.ConfirmCompletion(Author, 1, session.EndAt);
        session.ConfirmCompletion(Requester, 2, session.EndAt);
        Assert.Equal("session.invalid_transition", Assert.Throws<DomainException>(() => session.Cancel(Author, session.EndAt)).Code);
    }

    [Theory]
    [InlineData(14, 15, 15, 30, false)] // ends exactly when the booking starts
    [InlineData(16, 15, 17, 0, false)] // starts exactly when the booking ends
    [InlineData(15, 0, 15, 45, true)]
    [InlineData(16, 0, 16, 30, true)]
    [InlineData(15, 45, 16, 0, true)] // inside
    public void Bookings_overlap_as_half_open_periods(int startHour, int startMinute, int endHour, int endMinute, bool overlaps)
    {
        var booking = Scheduled().Bookings[0]; // 15:30-16:15 UTC
        var day = Start.Date;
        Assert.Equal(overlaps, booking.Overlaps(
            new DateTimeOffset(day.AddHours(startHour).AddMinutes(startMinute), TimeSpan.Zero),
            new DateTimeOffset(day.AddHours(endHour).AddMinutes(endMinute), TimeSpan.Zero)));
    }

    internal static ExchangeSession Scheduled(PostKind kind = PostKind.Offer) =>
        ExchangeSession.Schedule(Guid.NewGuid(), Accepted(kind), Author, 2, Start, Now).Session;

    [Fact]
    public void Settling_a_completed_session_posts_its_minutes_and_completes_the_exchange_once()
    {
        var exchange = Accepted(PostKind.Offer);
        var (session, _) = ExchangeSession.Schedule(Guid.NewGuid(), exchange, Requester, 2, Start, Now);
        var after = session.EndAt.AddMinutes(5);
        session.ConfirmCompletion(Requester, 1, after);
        Assert.Equal("credits.session_not_completed", Assert.Throws<DomainException>(() => session.Settle(Guid.NewGuid(), exchange, Requester, after)).Code);
        Assert.Equal(ExchangeStatus.Scheduled, exchange.Status);

        session.ConfirmCompletion(Author, 2, after);
        var (journal, completed) = session.Settle(Guid.NewGuid(), exchange, Author, after);

        Assert.Equal(session.Id, journal.SessionId);
        Assert.Equal([(Requester, -45), (Author, 45)], journal.Entries.Select(entry => (entry.MemberId!.Value, entry.DeltaMinutes)));
        Assert.NotNull(completed);
        Assert.Equal((ExchangeStatus.Completed, 4), (exchange.Status, exchange.Version));
        Assert.Equal(((ExchangeStatus?)ExchangeStatus.Scheduled, ExchangeStatus.Completed, (Guid?)Author), (completed.FromStatus, completed.ToStatus, completed.ActorId));
        Assert.False(exchange.Status.IsOpen());

        // A second settlement attempt adds no exchange step (the database refuses the second journal).
        var (_, again) = session.Settle(Guid.NewGuid(), exchange, Author, after);
        Assert.Null(again);
        Assert.Equal(4, exchange.Version);
        Assert.Equal("exchange.invalid_transition", Assert.Throws<DomainException>(() => exchange.Cancel(Author, 4, null, after)).Code);
    }

    private static Exchange Proposed(PostKind kind) =>
        Exchange.Invite(Guid.NewGuid(), Requester, new InvitedPost(Guid.NewGuid(), Author, kind, 45), null, Now.AddHours(-2)).Exchange;

    private static Exchange Accepted(PostKind kind)
    {
        var exchange = Proposed(kind);
        exchange.Accept(Author, 1, Now.AddHours(-1));
        return exchange;
    }
}
