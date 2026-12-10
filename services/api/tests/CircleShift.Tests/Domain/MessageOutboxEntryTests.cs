using CircleShift.Domain;
using CircleShift.Domain.Exchanges;
using CircleShift.Domain.Messaging;
using CircleShift.Domain.Posts;

namespace CircleShift.Tests.Domain;

public sealed class MessageOutboxEntryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 18, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_new_entry_waits_for_the_request_head_start_before_the_relay_may_take_it()
    {
        var entry = MessageOutboxEntry.For(NewMessage(), Now, TimeSpan.FromSeconds(5));

        Assert.Equal(MessageOutboxStatus.Pending, entry.Status);
        Assert.Equal(Now.AddSeconds(5), entry.NextAttemptAt);
        Assert.Equal(0, entry.Attempts);
    }

    [Fact]
    public void Claiming_counts_the_attempt_and_hides_the_entry_until_the_lease_ends()
    {
        var entry = MessageOutboxEntry.For(NewMessage(), Now, TimeSpan.Zero);
        entry.Claim(Now.AddSeconds(30));
        Assert.Equal((1, Now.AddSeconds(30)), (entry.Attempts, entry.NextAttemptAt));

        entry.MarkDelivered(Now.AddSeconds(1));
        Assert.Equal((MessageOutboxStatus.Delivered, Now.AddSeconds(1)), (entry.Status, entry.DeliveredAt));
        Assert.Equal("message_outbox.not_pending", Assert.Throws<DomainException>(() => entry.Claim(Now.AddMinutes(1))).Code);
        Assert.Throws<DomainException>(() => entry.MarkDelivered(Now));
    }

    [Fact]
    public void Failures_back_off_and_give_up_after_the_last_attempt()
    {
        var entry = MessageOutboxEntry.For(NewMessage(), Now, TimeSpan.Zero);
        entry.Claim(Now.AddSeconds(30));
        entry.MarkFailed("HttpRequestException", Now, maxAttempts: 2, MessageOutboxEntry.Backoff(entry.Attempts));
        Assert.Equal((MessageOutboxStatus.Pending, Now.AddSeconds(2), "HttpRequestException"), (entry.Status, entry.NextAttemptAt, entry.LastError));

        entry.Claim(Now.AddSeconds(40));
        entry.MarkFailed(new string('x', 80), Now, maxAttempts: 2, MessageOutboxEntry.Backoff(entry.Attempts));
        Assert.Equal(MessageOutboxStatus.Abandoned, entry.Status);
        Assert.Equal(MessageOutboxEntry.ErrorCodeMaxLength, entry.LastError!.Length);
        Assert.Null(entry.DeliveredAt);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 4)]
    [InlineData(5, 32)]
    [InlineData(8, 256)]
    [InlineData(9, 300)]
    [InlineData(30, 300)]
    public void Backoff_doubles_from_two_seconds_up_to_five_minutes(int attempts, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), MessageOutboxEntry.Backoff(attempts));

    private static Message NewMessage()
    {
        var author = Guid.NewGuid();
        var exchange = Exchange.Invite(Guid.NewGuid(), Guid.NewGuid(), new InvitedPost(Guid.NewGuid(), author, PostKind.Offer, 60), null, Now).Exchange;
        exchange.Accept(author, 1, Now);
        return Conversation.Open(Guid.NewGuid(), exchange, Now).Conversation.Append(Guid.NewGuid(), author, Guid.NewGuid(), "Hello", Now);
    }
}
