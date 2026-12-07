using CircleShift.Domain.Credits;
using CircleShift.Domain.Exchanges;

namespace CircleShift.Domain.Sessions;

/// <summary>
/// The one session booked for an accepted exchange: a fixed UTC start and end,
/// the provider who teaches and the learner who spends the credits. It holds
/// both members' time through <see cref="Bookings"/> and collects one
/// <see cref="CompletionConfirmation"/> per participant. Every change checks
/// the <see cref="Revision"/> the caller read.
/// </summary>
public sealed class ExchangeSession
{
    /// <summary>A session is booked at least this far ahead, like the suggested slots.</summary>
    public static readonly TimeSpan MinimumNotice = TimeSpan.FromHours(12);

    /// <summary>And at most this far ahead.</summary>
    public static readonly TimeSpan MaximumLead = TimeSpan.FromDays(28);

    private readonly List<SessionBooking> bookings = [];
    private readonly List<CompletionConfirmation> confirmations = [];

    private ExchangeSession()
    {
    }

    public Guid Id { get; private set; }

    public Guid ExchangeId { get; private set; }

    public Guid ProviderId { get; private set; }

    public Guid LearnerId { get; private set; }

    public DateTimeOffset StartAt { get; private set; }

    public DateTimeOffset EndAt { get; private set; }

    /// <summary>The session length, which is also the number of credit minutes it settles.</summary>
    public int Minutes { get; private set; }

    public SessionStatus Status { get; private set; }

    public int Revision { get; private set; }

    public Guid ScheduledById { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>When the second participant confirmed.</summary>
    public DateTimeOffset? CompletedAt { get; private set; }

    public DateTimeOffset? CancelledAt { get; private set; }

    public IReadOnlyList<SessionBooking> Bookings => bookings;

    public IReadOnlyList<CompletionConfirmation> Confirmations => confirmations;

    /// <summary>
    /// Books <paramref name="start"/> for an accepted exchange. The start must
    /// be a whole UTC quarter hour between <see cref="MinimumNotice"/> and
    /// <see cref="MaximumLead"/> from now; the length comes from the exchange.
    /// Returns the session (with both bookings) and the exchange's
    /// accepted → scheduled event, to be saved together.
    /// </summary>
    public static (ExchangeSession Session, ExchangeEvent Scheduled) Schedule(
        Guid id,
        Exchange exchange,
        Guid actorId,
        int expectedExchangeVersion,
        DateTimeOffset start,
        DateTimeOffset now)
    {
        if (id == Guid.Empty)
        {
            throw new DomainException("session.ids_required", "A session needs an id.");
        }

        var utcStart = start.ToUniversalTime();
        if (utcStart.Ticks % TimeSpan.TicksPerMinute != 0 || utcStart.Minute % 15 != 0)
        {
            throw new DomainException("session.start_invalid", "Sessions start on a quarter hour (:00, :15, :30 or :45).");
        }

        var utcNow = now.ToUniversalTime();
        if (utcStart < utcNow + MinimumNotice)
        {
            throw new DomainException("session.too_soon", $"Book a session at least {MinimumNotice.TotalHours:0} hours ahead.");
        }

        if (utcStart > utcNow + MaximumLead)
        {
            throw new DomainException("session.too_far", $"Book a session at most {MaximumLead.TotalDays:0} days ahead.");
        }

        // Participation, version and status last: the exchange only changes once every check passed.
        var scheduled = exchange.MarkScheduled(actorId, expectedExchangeVersion, now);
        var session = new ExchangeSession
        {
            Id = id,
            ExchangeId = exchange.Id,
            ProviderId = exchange.ProviderId,
            LearnerId = exchange.ProviderId == exchange.RequesterId ? exchange.RecipientId : exchange.RequesterId,
            StartAt = utcStart,
            EndAt = utcStart.AddMinutes(exchange.SessionMinutes),
            Minutes = exchange.SessionMinutes,
            Status = SessionStatus.Scheduled,
            Revision = 1,
            ScheduledById = actorId,
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
        };
        session.bookings.Add(SessionBooking.Hold(id, session.ProviderId, session.StartAt, session.EndAt));
        session.bookings.Add(SessionBooking.Hold(id, session.LearnerId, session.StartAt, session.EndAt));
        return (session, scheduled);
    }

    public bool IsParticipant(Guid memberId) => memberId == ProviderId || memberId == LearnerId;

    public bool HasConfirmed(Guid memberId) => confirmations.Any(confirmation => confirmation.MemberId == memberId);

    /// <summary>
    /// Records that <paramref name="memberId"/> confirms the session took
    /// place, once it has ended. Confirming again returns null and changes
    /// nothing, whatever revision is sent, so a retried request is harmless.
    /// The second confirmation completes the session.
    /// </summary>
    public CompletionConfirmation? ConfirmCompletion(Guid memberId, int expectedRevision, DateTimeOffset now)
    {
        RequireParticipant(memberId);
        if (HasConfirmed(memberId))
        {
            return null;
        }

        if (Status != SessionStatus.Scheduled)
        {
            throw new DomainException("session.invalid_transition", $"A {Status.ToName()} session cannot be confirmed.");
        }

        CheckRevision(expectedRevision);
        if (now.ToUniversalTime() < EndAt)
        {
            throw new DomainException("session.not_finished", "A session can be confirmed once it has ended.");
        }

        var confirmation = CompletionConfirmation.Record(Id, memberId, now);
        confirmations.Add(confirmation);
        if (HasConfirmed(ProviderId) && HasConfirmed(LearnerId))
        {
            Status = SessionStatus.Completed;
            CompletedAt = now.ToUniversalTime();
        }

        Touch(now);
        return confirmation;
    }

    /// <summary>
    /// Settles a completed session: the journal that moves its minutes from
    /// the learner to the provider, and the exchange's scheduled → completed
    /// step (null if the exchange is already completed). Both are saved in
    /// the transaction that recorded the completing confirmation; the
    /// database keeps a second journal for the same session from committing.
    /// </summary>
    public (CreditJournal Journal, ExchangeEvent? Completed) Settle(Guid journalId, Exchange exchange, Guid actorId, DateTimeOffset now)
    {
        if (exchange.Id != ExchangeId)
        {
            throw new InvalidOperationException("A session is settled together with its own exchange.");
        }

        var journal = CreditJournal.SettleSession(journalId, this, now);
        return (journal, exchange.MarkCompleted(actorId, now));
    }

    /// <summary>Cancels a session that has not started yet and releases both members' time.</summary>
    public void Cancel(Guid memberId, DateTimeOffset now)
    {
        RequireParticipant(memberId);
        if (Status != SessionStatus.Scheduled)
        {
            throw new DomainException("session.invalid_transition", $"A {Status.ToName()} session cannot be cancelled.");
        }

        if (now.ToUniversalTime() >= StartAt)
        {
            throw new DomainException("session.already_started", "This session has already started, so it can no longer be cancelled.");
        }

        Status = SessionStatus.Cancelled;
        CancelledAt = now.ToUniversalTime();
        foreach (var booking in bookings)
        {
            booking.Release(now);
        }

        Touch(now);
    }

    private void RequireParticipant(Guid memberId)
    {
        if (!IsParticipant(memberId))
        {
            throw new DomainException("session.not_found", "No session with this id.");
        }
    }

    private void CheckRevision(int expectedRevision)
    {
        if (expectedRevision != Revision)
        {
            throw new DomainException("session.stale_revision", "This session changed since you loaded it. Reload and try again.");
        }
    }

    private void Touch(DateTimeOffset now)
    {
        Revision++;
        UpdatedAt = now.ToUniversalTime();
    }
}
