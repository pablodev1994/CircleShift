namespace CircleShift.Infrastructure.Messaging;

/// <summary>The <c>Messaging</c> configuration section (real-time notice delivery).</summary>
public sealed class MessagingOptions
{
    public const string Section = "Messaging";

    /// <summary>Seconds between outbox relay rounds; 0 turns the background relay off (tests, CLI runs).</summary>
    public int OutboxIntervalSeconds { get; set; } = 2;

    /// <summary>Head start for the sending request's own delivery before the relay may announce a message.</summary>
    public int RelayAfterSeconds { get; set; } = 5;

    /// <summary>Notices per relay round.</summary>
    public int OutboxBatchSize { get; set; } = 50;

    /// <summary>How long a claimed notice is hidden from other relays.</summary>
    public int OutboxLeaseSeconds { get; set; } = 30;

    /// <summary>Relay attempts before a notice is given up (the message itself is kept and shows up in history).</summary>
    public int OutboxMaxAttempts { get; set; } = 8;

    public void Validate()
    {
        var problems = new List<string>();
        if (OutboxIntervalSeconds < 0)
        {
            problems.Add("OutboxIntervalSeconds must be 0 or more.");
        }

        if (RelayAfterSeconds is < 0 or > 300)
        {
            problems.Add("RelayAfterSeconds must be 0-300.");
        }

        if (OutboxBatchSize is < 1 or > 500)
        {
            problems.Add("OutboxBatchSize must be 1-500.");
        }

        if (OutboxLeaseSeconds is < 1 or > 3600)
        {
            problems.Add("OutboxLeaseSeconds must be 1-3600.");
        }

        if (OutboxMaxAttempts is < 1 or > 100)
        {
            problems.Add("OutboxMaxAttempts must be 1-100.");
        }

        if (problems.Count > 0)
        {
            throw new InvalidOperationException($"{Section} settings are invalid: {string.Join(" ", problems)}");
        }
    }
}
