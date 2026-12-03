namespace CircleShift.Domain.Exchanges;

/// <summary>
/// One audited step of an exchange: who moved it (no actor for automatic
/// expiry), from which status to which, why, and the exchange version it
/// produced. Events are only ever added; (exchange, version) is unique, so a
/// step can be recorded once.
/// </summary>
public sealed class ExchangeEvent
{
    private ExchangeEvent()
    {
    }

    public Guid Id { get; private set; }

    public Guid ExchangeId { get; private set; }

    /// <summary>The exchange version after this step; 1 for the invitation itself.</summary>
    public int Version { get; private set; }

    public Guid? ActorId { get; private set; }

    /// <summary>Null for the invitation.</summary>
    public ExchangeStatus? FromStatus { get; private set; }

    public ExchangeStatus ToStatus { get; private set; }

    public string? Reason { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    internal static ExchangeEvent Record(
        Guid exchangeId,
        int version,
        Guid? actorId,
        ExchangeStatus? from,
        ExchangeStatus to,
        string? reason,
        DateTimeOffset now) => new()
        {
            Id = Guid.NewGuid(),
            ExchangeId = exchangeId,
            Version = version,
            ActorId = actorId,
            FromStatus = from,
            ToStatus = to,
            Reason = reason,
            OccurredAt = now.ToUniversalTime(),
        };
}
