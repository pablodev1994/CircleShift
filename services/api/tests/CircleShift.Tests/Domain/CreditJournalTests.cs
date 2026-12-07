using CircleShift.Domain;
using CircleShift.Domain.Credits;
using CircleShift.Domain.Posts;
using CircleShift.Domain.Sessions;

namespace CircleShift.Tests.Domain;

public sealed class CreditJournalTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_completed_session_moves_its_minutes_from_the_learner_to_the_provider()
    {
        var session = Completed(PostKind.Offer);

        var journal = CreditJournal.SettleSession(Guid.NewGuid(), session, Now);

        Assert.Equal((CreditJournalKind.SessionSettlement, (Guid?)session.Id, (Guid?)null), (journal.Kind, journal.SessionId, journal.GranteeId));
        Assert.Equal(
            [(session.LearnerId, PostingType.Spend, -45), (session.ProviderId, PostingType.Earn, 45)],
            journal.Entries.Select(entry => (entry.MemberId!.Value, entry.PostingType, entry.DeltaMinutes)));
        Assert.Equal(0, journal.Entries.Sum(entry => entry.DeltaMinutes));
        Assert.All(journal.Entries, entry => Assert.Equal(journal.Id, entry.JournalId));
        Assert.Equal("Session of 45 minutes", journal.Memo);
    }

    [Fact]
    public void Only_completed_sessions_can_be_settled()
    {
        var scheduled = ExchangeSessionTests.Scheduled();
        Assert.Equal("credits.session_not_completed", Assert.Throws<DomainException>(() => CreditJournal.SettleSession(Guid.NewGuid(), scheduled, Now)).Code);

        scheduled.ConfirmCompletion(scheduled.ProviderId, 1, scheduled.EndAt);
        Assert.Equal("credits.session_not_completed", Assert.Throws<DomainException>(() => CreditJournal.SettleSession(Guid.NewGuid(), scheduled, Now)).Code);
    }

    [Fact]
    public void Bootstrap_credits_come_from_the_labelled_community_pool()
    {
        var member = Guid.NewGuid();

        var journal = CreditJournal.BootstrapGrant(Guid.NewGuid(), member, 120, Now);

        Assert.Equal((CreditJournalKind.BootstrapGrant, (Guid?)member, (Guid?)null), (journal.Kind, journal.GranteeId, journal.SessionId));
        Assert.Equal(
            [((Guid?)member, PostingType.Grant, 120), (null, PostingType.Issue, -120)],
            journal.Entries.Select(entry => (entry.MemberId, entry.PostingType, entry.DeltaMinutes)));
        Assert.Equal(0, journal.Entries.Sum(entry => entry.DeltaMinutes));
        Assert.Contains("Bootstrap", journal.Memo, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-60)]
    [InlineData(CreditJournal.BootstrapMaxMinutes + 1)]
    public void Bootstrap_grants_are_1_to_180_minutes(int minutes) =>
        Assert.Equal("credits.bootstrap_invalid", Assert.Throws<DomainException>(() => CreditJournal.BootstrapGrant(Guid.NewGuid(), Guid.NewGuid(), minutes, Now)).Code);

    [Fact]
    public void Journals_need_ids_and_grants_need_a_member()
    {
        Assert.Equal("credits.ids_required", Assert.Throws<DomainException>(() => CreditJournal.BootstrapGrant(Guid.Empty, Guid.NewGuid(), 60, Now)).Code);
        Assert.Equal("credits.member_required", Assert.Throws<DomainException>(() => CreditJournal.BootstrapGrant(Guid.NewGuid(), Guid.Empty, 60, Now)).Code);
    }

    [Fact]
    public void Names_round_trip()
    {
        foreach (var kind in Enum.GetValues<CreditJournalKind>())
        {
            Assert.Equal(kind, CreditNames.ParseKind(kind.ToName()));
        }

        foreach (var type in Enum.GetValues<PostingType>())
        {
            Assert.Equal(type, CreditNames.ParsePostingType(type.ToName()));
        }

        Assert.Throws<InvalidOperationException>(() => CreditNames.ParsePostingType("refund"));
    }

    private static ExchangeSession Completed(PostKind kind)
    {
        var session = ExchangeSessionTests.Scheduled(kind);
        session.ConfirmCompletion(session.ProviderId, 1, session.EndAt);
        session.ConfirmCompletion(session.LearnerId, 2, session.EndAt);
        return session;
    }
}
