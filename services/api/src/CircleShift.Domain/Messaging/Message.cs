namespace CircleShift.Domain.Messaging;

/// <summary>
/// One message, never edited. <see cref="ClientMessageId"/> is the delivery id
/// the sender's device picks before sending: a retry with the same id returns
/// the stored message instead of posting it twice.
/// </summary>
public sealed class Message
{
    public const int BodyMaxLength = 2000;

    private Message()
    {
    }

    public Guid Id { get; private set; }

    public Guid ConversationId { get; private set; }

    /// <summary>1, 2, 3… per conversation, without gaps.</summary>
    public long Sequence { get; private set; }

    public Guid SenderId { get; private set; }

    public Guid ClientMessageId { get; private set; }

    public string Body { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Whether a retry carries the same content as the stored message.</summary>
    public bool SameContent(string? body)
    {
        try
        {
            return CleanBody(body) == Body;
        }
        catch (DomainException)
        {
            return false;
        }
    }

    internal static Message Create(
        Guid id,
        Guid conversationId,
        long sequence,
        Guid senderId,
        Guid clientMessageId,
        string? body,
        DateTimeOffset now)
    {
        if (id == Guid.Empty || conversationId == Guid.Empty || senderId == Guid.Empty)
        {
            throw new DomainException("message.ids_required", "A message needs an id, a conversation and a sender.");
        }

        if (clientMessageId == Guid.Empty)
        {
            throw new DomainException("message.delivery_id_required", "Send a delivery id (a new UUID per message).");
        }

        if (sequence < 1)
        {
            throw new DomainException("message.sequence_invalid", "Message sequence numbers start at 1.");
        }

        return new Message
        {
            Id = id,
            ConversationId = conversationId,
            Sequence = sequence,
            SenderId = senderId,
            ClientMessageId = clientMessageId,
            Body = CleanBody(body),
            CreatedAt = now.ToUniversalTime(),
        };
    }

    /// <summary>Trims, normalizes line endings to \n and refuses empty, oversized or control-character text.</summary>
    public static string CleanBody(string? body)
    {
        var trimmed = body?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            throw new DomainException("message.body_invalid", "Write a message first.");
        }

        var normalized = trimmed.ReplaceLineEndings("\n");
        if (normalized.Length > BodyMaxLength)
        {
            throw new DomainException("message.body_invalid", $"Keep messages to {BodyMaxLength} characters.");
        }

        if (normalized.Any(character => char.IsControl(character) && character is not '\n' and not '\t'))
        {
            throw new DomainException("message.body_invalid", "Control characters are not allowed.");
        }

        return normalized;
    }
}
