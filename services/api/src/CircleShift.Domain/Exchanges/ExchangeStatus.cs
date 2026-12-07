namespace CircleShift.Domain.Exchanges;

/// <summary>
/// Where an exchange invitation stands. <see cref="Proposed"/> waits for the
/// recipient; <see cref="Accepted"/> means both members are now agreeing on a
/// slot; <see cref="Scheduled"/> means a session is booked for both;
/// <see cref="Completed"/> means both confirmed the session took place and its
/// credits were settled in the same transaction. <see cref="Declined"/>,
/// <see cref="Expired"/>, <see cref="Cancelled"/> and <see cref="Completed"/>
/// are final (see <c>docs/domain/exchange-lifecycle.md</c>).
/// </summary>
public enum ExchangeStatus
{
    Proposed,
    Accepted,
    Declined,
    Expired,
    Cancelled,
    Scheduled,
    Completed,
}

/// <summary>The lower-case names used in the API and the database.</summary>
public static class ExchangeStatuses
{
    public static IReadOnlyList<ExchangeStatus> All { get; } = Enum.GetValues<ExchangeStatus>();

    public static string ToName(this ExchangeStatus status) => status switch
    {
        ExchangeStatus.Proposed => "proposed",
        ExchangeStatus.Accepted => "accepted",
        ExchangeStatus.Declined => "declined",
        ExchangeStatus.Expired => "expired",
        ExchangeStatus.Cancelled => "cancelled",
        ExchangeStatus.Scheduled => "scheduled",
        ExchangeStatus.Completed => "completed",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown exchange status."),
    };

    public static bool TryParse(string? name, out ExchangeStatus status)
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

    public static bool IsOpen(this ExchangeStatus status) => status is ExchangeStatus.Proposed or ExchangeStatus.Accepted or ExchangeStatus.Scheduled;
}
