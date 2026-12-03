namespace CircleShift.Domain.Exchanges;

/// <summary>
/// Where an exchange invitation stands. <see cref="Proposed"/> waits for the
/// recipient; <see cref="Accepted"/> means both members are now agreeing on a
/// slot. <see cref="Declined"/>, <see cref="Expired"/> and
/// <see cref="Cancelled"/> are final. Scheduling, completion and settlement
/// states follow in later steps (see <c>docs/domain/exchange-lifecycle.md</c>).
/// </summary>
public enum ExchangeStatus
{
    Proposed,
    Accepted,
    Declined,
    Expired,
    Cancelled,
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

    public static bool IsOpen(this ExchangeStatus status) => status is ExchangeStatus.Proposed or ExchangeStatus.Accepted;
}
