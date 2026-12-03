using CircleShift.Domain;
using CircleShift.Domain.Exchanges;
using CircleShift.Domain.Posts;

namespace CircleShift.Tests.Domain;

public sealed class ExchangeTests
{
    private static readonly Guid Author = Guid.Parse("0a3c3f0e-0000-4000-8000-000000000001");
    private static readonly Guid Requester = Guid.Parse("0a3c3f0e-0000-4000-8000-000000000002");
    private static readonly Guid Stranger = Guid.Parse("0a3c3f0e-0000-4000-8000-000000000003");
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void An_invitation_to_an_offer_makes_the_author_the_provider()
    {
        var (exchange, created) = Invite(PostKind.Offer, "  Could we meet on Tuesdays?\r\nThanks ");

        Assert.Equal(ExchangeStatus.Proposed, exchange.Status);
        Assert.Equal(1, exchange.Version);
        Assert.Equal(Author, exchange.RecipientId);
        Assert.Equal(Author, exchange.ProviderId);
        Assert.Equal(45, exchange.SessionMinutes);
        Assert.Equal("Could we meet on Tuesdays?\nThanks", exchange.Message);
        Assert.Equal(Now.AddDays(7), exchange.ExpiresAt);
        Assert.Equal((1, (ExchangeStatus?)null, ExchangeStatus.Proposed, (Guid?)Requester), (created.Version, created.FromStatus, created.ToStatus, created.ActorId));
    }

    [Fact]
    public void An_invitation_to_a_request_makes_the_requester_the_provider()
    {
        var (exchange, _) = Invite(PostKind.Request);
        Assert.Equal(Requester, exchange.ProviderId);
    }

    [Fact]
    public void Members_cannot_invite_themselves_or_send_long_messages()
    {
        Assert.Equal("exchange.own_post", Assert.Throws<DomainException>(() =>
            Exchange.Invite(Guid.NewGuid(), Author, new InvitedPost(Guid.NewGuid(), Author, PostKind.Offer, 60), null, Now)).Code);
        Assert.Equal("exchange.message_invalid", Assert.Throws<DomainException>(() => Invite(PostKind.Offer, new string('x', 501))).Code);
        Assert.Equal("exchange.message_invalid", Assert.Throws<DomainException>(() => Invite(PostKind.Offer, "bell\a")).Code);
    }

    [Fact]
    public void The_recipient_accepts_and_each_step_bumps_the_version()
    {
        var (exchange, _) = Invite(PostKind.Offer);

        var accepted = exchange.Accept(Author, 1, Now.AddHours(1));

        Assert.Equal(ExchangeStatus.Accepted, exchange.Status);
        Assert.Equal(2, exchange.Version);
        Assert.Equal(Now.AddHours(1), exchange.RespondedAt);
        Assert.Equal((2, (ExchangeStatus?)ExchangeStatus.Proposed, ExchangeStatus.Accepted), (accepted.Version, accepted.FromStatus, accepted.ToStatus));
    }

    [Fact]
    public void Only_the_recipient_answers_and_strangers_are_told_nothing()
    {
        var (exchange, _) = Invite(PostKind.Offer);

        Assert.Equal("exchange.not_allowed", Assert.Throws<DomainException>(() => exchange.Accept(Requester, 1, Now)).Code);
        Assert.Equal("exchange.not_allowed", Assert.Throws<DomainException>(() => exchange.Decline(Requester, 1, null, Now)).Code);
        Assert.Equal("exchange.not_found", Assert.Throws<DomainException>(() => exchange.Accept(Stranger, 1, Now)).Code);
        Assert.Equal("exchange.not_found", Assert.Throws<DomainException>(() => exchange.Cancel(Stranger, 1, null, Now)).Code);
        Assert.Equal(1, exchange.Version);
    }

    [Fact]
    public void A_stale_version_is_refused_without_changes()
    {
        var (exchange, _) = Invite(PostKind.Offer);
        exchange.Accept(Author, 1, Now);

        var error = Assert.Throws<DomainException>(() => exchange.Cancel(Requester, 1, null, Now));

        Assert.Equal("exchange.stale_version", error.Code);
        Assert.Equal(ExchangeStatus.Accepted, exchange.Status);
    }

    [Fact]
    public void Answered_invitations_cannot_be_answered_again()
    {
        var (exchange, _) = Invite(PostKind.Offer);
        exchange.Decline(Author, 1, "  Not this month ", Now);

        Assert.Equal("exchange.invalid_transition", Assert.Throws<DomainException>(() => exchange.Accept(Author, 2, Now)).Code);
        Assert.Equal("exchange.invalid_transition", Assert.Throws<DomainException>(() => exchange.Cancel(Requester, 2, null, Now)).Code);
    }

    [Fact]
    public void Requesters_withdraw_proposals_and_either_side_cancels_accepted_ones()
    {
        var (proposed, _) = Invite(PostKind.Offer);
        Assert.Equal("exchange.not_allowed", Assert.Throws<DomainException>(() => proposed.Cancel(Author, 1, null, Now)).Code);
        var withdrawn = proposed.Cancel(Requester, 1, null, Now);
        Assert.Equal(ExchangeStatus.Cancelled, withdrawn.ToStatus);
        Assert.Null(proposed.RespondedAt);

        var (accepted, _) = Invite(PostKind.Offer);
        accepted.Accept(Author, 1, Now);
        var cancelled = accepted.Cancel(Author, 2, "Moving away", Now);
        Assert.Equal(("Moving away", (Guid?)Author), (cancelled.Reason, cancelled.ActorId));
    }

    [Fact]
    public void Unanswered_invitations_expire_after_seven_days_with_no_actor()
    {
        var (exchange, _) = Invite(PostKind.Offer);

        Assert.Null(exchange.ExpireIfDue(Now.AddDays(7).AddTicks(-1)));
        var expired = exchange.ExpireIfDue(Now.AddDays(7));

        Assert.NotNull(expired);
        Assert.Null(expired.ActorId);
        Assert.Equal(ExchangeStatus.Expired, exchange.Status);
        Assert.Null(exchange.ExpireIfDue(Now.AddDays(8)));
    }

    [Fact]
    public void Late_answers_are_told_the_invitation_expired_even_before_the_sweep()
    {
        var (exchange, _) = Invite(PostKind.Offer);

        Assert.Equal("exchange.expired", Assert.Throws<DomainException>(() => exchange.Accept(Author, 1, Now.AddDays(7))).Code);
        Assert.Equal("exchange.expired", Assert.Throws<DomainException>(() => exchange.Cancel(Requester, 1, null, Now.AddDays(8))).Code);
        Assert.Equal(ExchangeStatus.Proposed, exchange.Status);
    }

    [Fact]
    public void Accepted_exchanges_do_not_expire()
    {
        var (exchange, _) = Invite(PostKind.Offer);
        exchange.Accept(Author, 1, Now);

        Assert.Null(exchange.ExpireIfDue(Now.AddDays(30)));
        Assert.Equal(ExchangeStatus.Cancelled, exchange.Cancel(Requester, 2, null, Now.AddDays(30)).ToStatus);
    }

    [Fact]
    public void Reasons_are_single_lines_up_to_300_characters()
    {
        var (exchange, _) = Invite(PostKind.Offer);
        Assert.Equal("exchange.reason_invalid", Assert.Throws<DomainException>(() => exchange.Decline(Author, 1, new string('r', 301), Now)).Code);
        Assert.Equal("exchange.reason_invalid", Assert.Throws<DomainException>(() => exchange.Decline(Author, 1, "two\nlines", Now)).Code);
        Assert.Null(exchange.Decline(Author, 1, "   ", Now).Reason);
    }

    private static (Exchange Exchange, ExchangeEvent Created) Invite(PostKind kind, string? message = null) =>
        Exchange.Invite(Guid.NewGuid(), Requester, new InvitedPost(Guid.NewGuid(), Author, kind, 45), message, Now);
}
