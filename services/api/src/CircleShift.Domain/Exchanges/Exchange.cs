using CircleShift.Domain.Posts;

namespace CircleShift.Domain.Exchanges;

/// <summary>
/// An invitation from one member (the requester) to the author of a post (the
/// recipient) to exchange one session. The provider is whoever teaches: the
/// author of an offer, or the requester answering a request. Every step checks
/// the version the caller read and returns the audit event to store with it.
/// </summary>
public sealed class Exchange
{
    public const int MessageMaxLength = 500;
    public const int ReasonMaxLength = 300;
    public static readonly TimeSpan AnswerWindow = TimeSpan.FromDays(7);

    private Exchange()
    {
    }

    public Guid Id { get; private set; }

    public Guid PostId { get; private set; }

    public Guid RequesterId { get; private set; }

    public Guid RecipientId { get; private set; }

    /// <summary>The participant who teaches the skill; the other one learns.</summary>
    public Guid ProviderId { get; private set; }

    /// <summary>Copied from the post when inviting, so later post edits do not change an agreed session.</summary>
    public int SessionMinutes { get; private set; }

    public string Message { get; private set; } = string.Empty;

    public ExchangeStatus Status { get; private set; }

    public int Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>When an unanswered invitation expires.</summary>
    public DateTimeOffset ExpiresAt { get; private set; }

    /// <summary>When the recipient accepted or declined.</summary>
    public DateTimeOffset? RespondedAt { get; private set; }

    public static (Exchange Exchange, ExchangeEvent Created) Invite(
        Guid id,
        Guid requesterId,
        InvitedPost post,
        string? message,
        DateTimeOffset now)
    {
        if (id == Guid.Empty || requesterId == Guid.Empty || post.Id == Guid.Empty || post.AuthorId == Guid.Empty)
        {
            throw new DomainException("exchange.ids_required", "An exchange needs a post, its author and a requester.");
        }

        if (requesterId == post.AuthorId)
        {
            throw new DomainException("exchange.own_post", "You cannot invite yourself to your own post.");
        }

        if (post.SessionMinutes is < Post.SessionMinutesMin or > Post.SessionMinutesMax)
        {
            throw new DomainException("exchange.session_minutes_invalid", "The post's session length is out of range.");
        }

        var exchange = new Exchange
        {
            Id = id,
            PostId = post.Id,
            RequesterId = requesterId,
            RecipientId = post.AuthorId,
            ProviderId = post.Kind == PostKind.Offer ? post.AuthorId : requesterId,
            SessionMinutes = post.SessionMinutes,
            Message = CleanText(message, MessageMaxLength, "exchange.message_invalid", allowNewLines: true) ?? string.Empty,
            Status = ExchangeStatus.Proposed,
            Version = 1,
            CreatedAt = now.ToUniversalTime(),
            UpdatedAt = now.ToUniversalTime(),
            ExpiresAt = now.ToUniversalTime() + AnswerWindow,
        };
        return (exchange, ExchangeEvent.Record(id, 1, requesterId, null, ExchangeStatus.Proposed, null, now));
    }

    public bool IsParticipant(Guid memberId) => memberId == RequesterId || memberId == RecipientId;

    public bool IsDueToExpire(DateTimeOffset now) => Status == ExchangeStatus.Proposed && now >= ExpiresAt;

    /// <summary>Expires an unanswered invitation once its answer window has passed; null if nothing changed.</summary>
    public ExchangeEvent? ExpireIfDue(DateTimeOffset now) =>
        IsDueToExpire(now) ? Move(null, ExchangeStatus.Expired, null, now) : null;

    public ExchangeEvent Accept(Guid actorId, int expectedVersion, DateTimeOffset now)
    {
        RequireRecipient(actorId, "accept");
        RequireAnswerable(expectedVersion, now);
        RespondedAt = now.ToUniversalTime();
        return Move(actorId, ExchangeStatus.Accepted, null, now);
    }

    public ExchangeEvent Decline(Guid actorId, int expectedVersion, string? reason, DateTimeOffset now)
    {
        RequireRecipient(actorId, "decline");
        RequireAnswerable(expectedVersion, now);
        var cleaned = CleanText(reason, ReasonMaxLength, "exchange.reason_invalid", allowNewLines: false);
        RespondedAt = now.ToUniversalTime();
        return Move(actorId, ExchangeStatus.Declined, cleaned, now);
    }

    /// <summary>
    /// The requester can withdraw an unanswered invitation; once accepted or
    /// scheduled, either participant can cancel (the caller releases a
    /// scheduled session in the same save).
    /// </summary>
    public ExchangeEvent Cancel(Guid actorId, int expectedVersion, string? reason, DateTimeOffset now)
    {
        if (!IsParticipant(actorId))
        {
            throw new DomainException("exchange.not_found", "No exchange with this id.");
        }

        RequireNotExpired(now);
        CheckVersion(expectedVersion);
        var allowed = Status switch
        {
            ExchangeStatus.Proposed => actorId == RequesterId,
            ExchangeStatus.Accepted or ExchangeStatus.Scheduled => true,
            _ => throw Invalid($"A {Status.ToName()} exchange cannot be cancelled."),
        };
        if (!allowed)
        {
            throw new DomainException("exchange.not_allowed", "Only the member who sent the invitation can withdraw it. Decline it instead.");
        }

        var cleaned = CleanText(reason, ReasonMaxLength, "exchange.reason_invalid", allowNewLines: false);
        return Move(actorId, ExchangeStatus.Cancelled, cleaned, now);
    }

    /// <summary>
    /// Records that a session was booked for this accepted exchange. Called by
    /// <see cref="Sessions.ExchangeSession.Schedule"/>, which checks the slot.
    /// </summary>
    internal ExchangeEvent MarkScheduled(Guid actorId, int expectedVersion, DateTimeOffset now)
    {
        if (!IsParticipant(actorId))
        {
            throw new DomainException("exchange.not_found", "No exchange with this id.");
        }

        RequireNotExpired(now);
        CheckVersion(expectedVersion);
        if (Status != ExchangeStatus.Accepted)
        {
            throw Invalid($"Only accepted exchanges can be scheduled; this one is {Status.ToName()}.");
        }

        return Move(actorId, ExchangeStatus.Scheduled, null, now);
    }

    /// <summary>
    /// Records that the exchange's session was completed and settled. Called
    /// with the confirmation that completed the session, by its member; a
    /// completed exchange returns null, so a repeated settlement adds nothing.
    /// </summary>
    internal ExchangeEvent? MarkCompleted(Guid actorId, DateTimeOffset now)
    {
        if (Status == ExchangeStatus.Completed)
        {
            return null;
        }

        if (Status != ExchangeStatus.Scheduled)
        {
            throw Invalid($"Only scheduled exchanges can be completed; this one is {Status.ToName()}.");
        }

        return Move(actorId, ExchangeStatus.Completed, null, now);
    }

    private void RequireRecipient(Guid actorId, string action)
    {
        if (!IsParticipant(actorId))
        {
            throw new DomainException("exchange.not_found", "No exchange with this id.");
        }

        if (actorId != RecipientId)
        {
            throw new DomainException("exchange.not_allowed", $"Only the invited member can {action} this invitation.");
        }
    }

    private void RequireAnswerable(int expectedVersion, DateTimeOffset now)
    {
        RequireNotExpired(now);
        CheckVersion(expectedVersion);
        if (Status != ExchangeStatus.Proposed)
        {
            throw Invalid($"Only proposed invitations can be answered; this one is {Status.ToName()}.");
        }
    }

    /// <summary>An expired invitation says so, even to a caller holding an old version.</summary>
    private void RequireNotExpired(DateTimeOffset now)
    {
        if (Status == ExchangeStatus.Expired || IsDueToExpire(now))
        {
            throw new DomainException("exchange.expired", "This invitation expired without an answer.");
        }
    }

    private void CheckVersion(int expectedVersion)
    {
        if (expectedVersion != Version)
        {
            throw new DomainException("exchange.stale_version", "This exchange changed since you loaded it. Reload and try again.");
        }
    }

    private ExchangeEvent Move(Guid? actorId, ExchangeStatus to, string? reason, DateTimeOffset now)
    {
        var from = Status;
        Status = to;
        UpdatedAt = now.ToUniversalTime();
        Version++;
        return ExchangeEvent.Record(Id, Version, actorId, from, to, reason, now);
    }

    private static DomainException Invalid(string message) => new("exchange.invalid_transition", message);

    private static string? CleanText(string? text, int maxLength, string code, bool allowNewLines)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        if (trimmed.Length > maxLength)
        {
            throw new DomainException(code, $"Keep it to {maxLength} characters.");
        }

        if (trimmed.Any(character => char.IsControl(character) && !(allowNewLines && character is '\n' or '\r')))
        {
            throw new DomainException(code, "Control characters are not allowed.");
        }

        return trimmed.ReplaceLineEndings("\n");
    }
}

/// <summary>What an invitation copies from the post it answers.</summary>
public sealed record InvitedPost(Guid Id, Guid AuthorId, PostKind Kind, int SessionMinutes);
