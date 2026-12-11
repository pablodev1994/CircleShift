namespace CircleShift.Application.Abstractions;

/// <summary>
/// Tells connected clients about a message that is already stored. Called only
/// after the message's transaction committed (persist before notify), so a
/// notice never points at a message that could still roll back. Delivery is
/// best effort: a client that missed a notice catches up from history by
/// sequence number.
/// </summary>
public interface IMessageNotifier
{
    Task MessageStoredAsync(StoredMessageNotice notice, CancellationToken cancellationToken = default);
}

/// <param name="MemberIds">Every member of the conversation, sender included (their other devices).</param>
public sealed record StoredMessageNotice(
    Guid ConversationId,
    Guid MessageId,
    long Sequence,
    Guid SenderId,
    Guid ClientMessageId,
    string Body,
    DateTimeOffset CreatedAt,
    IReadOnlyList<Guid> MemberIds);

/// <summary>Used when no real-time transport is configured (CLI commands, workers).</summary>
public sealed class NoMessageNotifier : IMessageNotifier
{
    public Task MessageStoredAsync(StoredMessageNotice notice, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
