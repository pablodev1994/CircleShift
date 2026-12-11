namespace CircleShift.Domain.Messaging;

/// <summary>
/// The promise to announce one stored message to connected clients. It is
/// written in the same transaction as the message, so a crash between the
/// commit and the real-time notice never loses the notice: the request tries
/// to deliver it at once, and the outbox relay picks up whatever is still
/// pending (at least once — clients dedupe by message id).
/// </summary>
public sealed class MessageOutboxEntry
{
    public const int ErrorCodeMaxLength = 60;

    private MessageOutboxEntry()
    {
    }

    public Guid MessageId { get; private set; }

    public Guid ConversationId { get; private set; }

    public MessageOutboxStatus Status { get; private set; }

    /// <summary>Delivery attempts made by the relay (the request's own attempt is not counted).</summary>
    public int Attempts { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>When the relay may pick the entry up; also the lease end while a relay works on it.</summary>
    public DateTimeOffset NextAttemptAt { get; private set; }

    public DateTimeOffset? DeliveredAt { get; private set; }

    /// <summary>A short error code (exception type) of the last failed attempt; never message text.</summary>
    public string? LastError { get; private set; }

    /// <param name="relayAfter">
    /// Head start for the sending request's own delivery, so the relay does not
    /// normally announce the same message a second time.
    /// </param>
    public static MessageOutboxEntry For(Message message, DateTimeOffset now, TimeSpan relayAfter) => new()
    {
        MessageId = message.Id,
        ConversationId = message.ConversationId,
        Status = MessageOutboxStatus.Pending,
        CreatedAt = now.ToUniversalTime(),
        NextAttemptAt = (now + relayAfter).ToUniversalTime(),
    };

    /// <summary>A relay starts an attempt: the entry stays pending but other relays skip it until <paramref name="leaseUntil"/>.</summary>
    public void Claim(DateTimeOffset leaseUntil)
    {
        RequirePending();
        Attempts++;
        NextAttemptAt = leaseUntil.ToUniversalTime();
    }

    public void MarkDelivered(DateTimeOffset now)
    {
        RequirePending();
        Status = MessageOutboxStatus.Delivered;
        DeliveredAt = now.ToUniversalTime();
        LastError = null;
    }

    /// <summary>
    /// Records a failed attempt: tries again after <paramref name="retryAfter"/>,
    /// or gives up after <paramref name="maxAttempts"/> relay attempts (clients
    /// still find the message in history when they reconnect).
    /// </summary>
    public void MarkFailed(string errorCode, DateTimeOffset now, int maxAttempts, TimeSpan retryAfter)
    {
        RequirePending();
        LastError = errorCode.Length > ErrorCodeMaxLength ? errorCode[..ErrorCodeMaxLength] : errorCode;
        if (Attempts >= maxAttempts)
        {
            Status = MessageOutboxStatus.Abandoned;
            return;
        }

        NextAttemptAt = (now + retryAfter).ToUniversalTime();
    }

    /// <summary>Retry delay after <paramref name="attempts"/> relay attempts: 2 s doubling, at most 5 minutes.</summary>
    public static TimeSpan Backoff(int attempts) =>
        TimeSpan.FromSeconds(Math.Min(300, 2 * Math.Pow(2, Math.Max(0, attempts - 1))));

    private void RequirePending()
    {
        if (Status != MessageOutboxStatus.Pending)
        {
            throw new DomainException("message_outbox.not_pending", "This notice was already delivered or given up.");
        }
    }
}

public enum MessageOutboxStatus
{
    Pending,
    Delivered,
    Abandoned,
}

public static class MessageOutboxStatusNames
{
    public static string ToName(this MessageOutboxStatus status) => status switch
    {
        MessageOutboxStatus.Pending => "pending",
        MessageOutboxStatus.Delivered => "delivered",
        MessageOutboxStatus.Abandoned => "abandoned",
        _ => throw new ArgumentOutOfRangeException(nameof(status)),
    };

    public static MessageOutboxStatus Parse(string value) => value switch
    {
        "pending" => MessageOutboxStatus.Pending,
        "delivered" => MessageOutboxStatus.Delivered,
        "abandoned" => MessageOutboxStatus.Abandoned,
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };
}
