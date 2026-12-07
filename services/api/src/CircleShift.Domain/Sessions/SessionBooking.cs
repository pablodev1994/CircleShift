namespace CircleShift.Domain.Sessions;

/// <summary>
/// One participant's hold on the session's time. Each member has one booking
/// per session; the database refuses two unreleased bookings of the same
/// member whose times overlap, so a member can never be booked twice at once,
/// even when two exchanges are scheduled at the same moment.
/// </summary>
public sealed class SessionBooking
{
    private SessionBooking()
    {
    }

    public Guid SessionId { get; private set; }

    public Guid MemberId { get; private set; }

    public DateTimeOffset StartAt { get; private set; }

    public DateTimeOffset EndAt { get; private set; }

    /// <summary>Set when the session is cancelled; a released booking no longer blocks the member's time.</summary>
    public DateTimeOffset? ReleasedAt { get; private set; }

    public bool IsActive => ReleasedAt is null;

    internal static SessionBooking Hold(Guid sessionId, Guid memberId, DateTimeOffset start, DateTimeOffset end) => new()
    {
        SessionId = sessionId,
        MemberId = memberId,
        StartAt = start,
        EndAt = end,
    };

    internal void Release(DateTimeOffset now) => ReleasedAt ??= now.ToUniversalTime();

    /// <summary>Half-open overlap: a session ending at 10:00 does not clash with one starting at 10:00.</summary>
    public bool Overlaps(DateTimeOffset start, DateTimeOffset end) => IsActive && StartAt < end && start < EndAt;
}
