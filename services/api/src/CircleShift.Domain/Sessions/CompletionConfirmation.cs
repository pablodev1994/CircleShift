namespace CircleShift.Domain.Sessions;

/// <summary>
/// A participant's statement that the session took place. Each member
/// confirms a session at most once (unique session + member); credits are
/// only settled after both participants have confirmed.
/// </summary>
public sealed class CompletionConfirmation
{
    private CompletionConfirmation()
    {
    }

    public Guid Id { get; private set; }

    public Guid SessionId { get; private set; }

    public Guid MemberId { get; private set; }

    public DateTimeOffset ConfirmedAt { get; private set; }

    internal static CompletionConfirmation Record(Guid sessionId, Guid memberId, DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(),
        SessionId = sessionId,
        MemberId = memberId,
        ConfirmedAt = now.ToUniversalTime(),
    };
}
