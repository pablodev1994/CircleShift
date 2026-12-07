namespace CircleShift.Domain.Sessions;

/// <summary>
/// Where a booked session stands. <see cref="Scheduled"/> holds both members'
/// time; it becomes <see cref="Completed"/> once both have confirmed that it
/// took place, or <see cref="Cancelled"/> (time released) if either cancels
/// before it starts. Completed and cancelled are final.
/// </summary>
public enum SessionStatus
{
    Scheduled,
    Completed,
    Cancelled,
}

/// <summary>The lower-case names used in the API and the database.</summary>
public static class SessionStatuses
{
    public static IReadOnlyList<SessionStatus> All { get; } = Enum.GetValues<SessionStatus>();

    public static string ToName(this SessionStatus status) => status switch
    {
        SessionStatus.Scheduled => "scheduled",
        SessionStatus.Completed => "completed",
        SessionStatus.Cancelled => "cancelled",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown session status."),
    };

    public static bool TryParse(string? name, out SessionStatus status)
    {
        var trimmed = name?.Trim().ToLowerInvariant();
        foreach (var candidate in All)
        {
            if (candidate.ToName() == trimmed)
            {
                status = candidate;
                return true;
            }
        }

        status = default;
        return false;
    }
}
