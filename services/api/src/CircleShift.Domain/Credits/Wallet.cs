namespace CircleShift.Domain.Credits;

/// <summary>
/// The spending rule for a member's time credits. A learner's wallet must
/// cover a session when it is booked, counting the minutes already held by
/// their other booked sessions, so the settlement that follows the session
/// can never take a wallet below zero.
/// </summary>
public static class Wallet
{
    /// <summary>The labelled starting credits a member can claim once: two hour-long sessions.</summary>
    public const int BootstrapMinutes = 120;

    /// <summary>Minutes the member can still commit to new sessions as a learner.</summary>
    public static int Available(int balance, int held) => balance - held;

    /// <summary>Refuses a booking the learner's free credits do not cover.</summary>
    public static void RequireAffordable(int balance, int held, int sessionMinutes)
    {
        if (sessionMinutes < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(sessionMinutes), sessionMinutes, "A session lasts at least one minute.");
        }

        var available = Available(balance, held);
        if (available < sessionMinutes)
        {
            // Either participant may book, so the message never shows the learner's balance.
            throw new DomainException(
                "credits.insufficient",
                $"The learner does not have {sessionMinutes} free credit minutes for this session. Their wallet shows what is held by other sessions.");
        }
    }
}
