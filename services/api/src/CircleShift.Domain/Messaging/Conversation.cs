using CircleShift.Domain.Exchanges;

namespace CircleShift.Domain.Messaging;

/// <summary>
/// The private thread of one exchange. Its members are the exchange's two
/// participants, stored in <see cref="ConversationMember"/> rows so access
/// checks never depend on the exchange's current state. Messages get gap-free
/// sequence numbers from <see cref="LastSequence"/>, which also orders history
/// and lets clients catch up after a reconnect.
/// </summary>
public sealed class Conversation
{
    private Conversation()
    {
    }

    public Guid Id { get; private set; }

    public Guid ExchangeId { get; private set; }

    /// <summary>Sequence of the newest message; 0 while the conversation is empty.</summary>
    public long LastSequence { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? LastMessageAt { get; private set; }

    /// <summary>A conversation can be opened once the invitation was accepted.</summary>
    public static bool CanOpen(ExchangeStatus status) =>
        status is ExchangeStatus.Accepted or ExchangeStatus.Scheduled or ExchangeStatus.Completed;

    /// <summary>New messages are accepted while the exchange was agreed and not cancelled.</summary>
    public static bool AcceptsMessages(ExchangeStatus status) => CanOpen(status);

    public static (Conversation Conversation, ConversationMember[] Members) Open(Guid id, Exchange exchange, DateTimeOffset now)
    {
        if (id == Guid.Empty)
        {
            throw new DomainException("conversation.id_required", "A conversation needs an id.");
        }

        if (!CanOpen(exchange.Status))
        {
            throw new DomainException(
                "conversation.exchange_not_agreed",
                "Messages open once the invitation is accepted.");
        }

        var conversation = new Conversation
        {
            Id = id,
            ExchangeId = exchange.Id,
            LastSequence = 0,
            CreatedAt = now.ToUniversalTime(),
        };
        return (conversation,
        [
            ConversationMember.Join(id, exchange.RequesterId, now),
            ConversationMember.Join(id, exchange.RecipientId, now),
        ]);
    }

    /// <summary>
    /// Stores a message as the next one in this conversation. The caller saves
    /// the conversation and the message together, under a lock on this row, so
    /// two senders never get the same sequence number.
    /// </summary>
    public Message Append(Guid messageId, Guid senderId, Guid clientMessageId, string? body, DateTimeOffset now)
    {
        var message = Message.Create(messageId, Id, LastSequence + 1, senderId, clientMessageId, body, now);
        LastSequence = message.Sequence;
        LastMessageAt = message.CreatedAt;
        return message;
    }
}
