using CircleShift.Domain;
using CircleShift.Domain.Exchanges;
using CircleShift.Domain.Messaging;
using CircleShift.Domain.Posts;

namespace CircleShift.Tests.Domain;

public sealed class MessagingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Requester = Guid.NewGuid();
    private static readonly Guid Author = Guid.NewGuid();

    [Fact]
    public void A_conversation_opens_only_for_an_agreed_exchange()
    {
        var exchange = Proposed();
        var refused = Assert.Throws<DomainException>(() => Conversation.Open(Guid.NewGuid(), exchange, Now));
        Assert.Equal("conversation.exchange_not_agreed", refused.Code);

        exchange.Accept(Author, 1, Now);
        var (conversation, members) = Conversation.Open(Guid.NewGuid(), exchange, Now);

        Assert.Equal(exchange.Id, conversation.ExchangeId);
        Assert.Equal(0, conversation.LastSequence);
        Assert.Null(conversation.LastMessageAt);
        Assert.Equal([Requester, Author], members.Select(member => member.MemberId));
        Assert.All(members, member => Assert.Equal(0, member.LastReadSequence));
    }

    [Theory]
    [InlineData(ExchangeStatus.Proposed, false)]
    [InlineData(ExchangeStatus.Accepted, true)]
    [InlineData(ExchangeStatus.Scheduled, true)]
    [InlineData(ExchangeStatus.Completed, true)]
    [InlineData(ExchangeStatus.Declined, false)]
    [InlineData(ExchangeStatus.Expired, false)]
    [InlineData(ExchangeStatus.Cancelled, false)]
    public void Messages_are_accepted_only_while_the_exchange_stands(ExchangeStatus status, bool accepted) =>
        Assert.Equal(accepted, Conversation.AcceptsMessages(status));

    [Fact]
    public void Appended_messages_get_consecutive_sequence_numbers()
    {
        var conversation = Opened();

        var first = conversation.Append(Guid.NewGuid(), Requester, Guid.NewGuid(), "  Hi!\r\nTuesday?  ", Now);
        var second = conversation.Append(Guid.NewGuid(), Author, Guid.NewGuid(), "Tuesday works.", Now.AddMinutes(1));

        Assert.Equal((1L, 2L), (first.Sequence, second.Sequence));
        Assert.Equal("Hi!\nTuesday?", first.Body);
        Assert.Equal(2, conversation.LastSequence);
        Assert.Equal(Now.AddMinutes(1), conversation.LastMessageAt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    [InlineData("bell\u0007")]
    [InlineData("escape\u001b[31m")]
    public void Empty_or_control_character_bodies_are_refused(string? body)
    {
        var conversation = Opened();
        var error = Assert.Throws<DomainException>(() => conversation.Append(Guid.NewGuid(), Requester, Guid.NewGuid(), body, Now));
        Assert.Equal("message.body_invalid", error.Code);
        Assert.Equal(0, conversation.LastSequence);
    }

    [Fact]
    public void Bodies_are_limited_after_normalizing_line_endings()
    {
        Assert.Equal(Message.BodyMaxLength, Message.CleanBody(new string('a', Message.BodyMaxLength)).Length);
        Assert.Equal("message.body_invalid", Assert.Throws<DomainException>(() => Message.CleanBody(new string('a', Message.BodyMaxLength + 1))).Code);

        // 2,002 characters with \r\n, 1,335 once each line break is one \n.
        var lines = string.Concat(Enumerable.Repeat("a\r\n", 667)) + "a";
        Assert.True(lines.Length > Message.BodyMaxLength);
        Assert.Equal(1335, Message.CleanBody(lines).Length);
        Assert.Equal("tab\tkept", Message.CleanBody("tab\tkept"));
    }

    [Fact]
    public void A_delivery_id_is_required()
    {
        var error = Assert.Throws<DomainException>(() => Opened().Append(Guid.NewGuid(), Requester, Guid.Empty, "Hi", Now));
        Assert.Equal("message.delivery_id_required", error.Code);
    }

    [Fact]
    public void Retries_compare_the_cleaned_text()
    {
        var message = Opened().Append(Guid.NewGuid(), Requester, Guid.NewGuid(), "Hi there", Now);

        Assert.True(message.SameContent("  Hi there \n"));
        Assert.False(message.SameContent("Hi there!"));
        Assert.False(message.SameContent(""));
    }

    [Fact]
    public void Reading_never_moves_backwards()
    {
        var (_, members) = Conversation.Open(Guid.NewGuid(), Accepted(), Now);
        var member = members[0];

        member.MarkRead(5);
        member.MarkRead(3);

        Assert.Equal(5, member.LastReadSequence);
    }

    private static Conversation Opened() => Conversation.Open(Guid.NewGuid(), Accepted(), Now).Conversation;

    private static Exchange Accepted()
    {
        var exchange = Proposed();
        exchange.Accept(Author, 1, Now);
        return exchange;
    }

    private static Exchange Proposed() =>
        Exchange.Invite(Guid.NewGuid(), Requester, new InvitedPost(Guid.NewGuid(), Author, PostKind.Offer, 60), null, Now).Exchange;
}
