namespace CircleShift.Domain.Circles;

/// <summary>
/// A scheduled skill jam of one circle with a fixed number of seats. Times are
/// UTC quarter hours; clients show them in each reader's time zone.
/// <see cref="ReservedCount"/> is the number of active reservations, kept on the
/// event so taking a seat only needs the event row, and the database refuses a
/// count above <see cref="Capacity"/> or one that disagrees with the
/// reservations (migration <c>CirclesAndEventReservations</c>).
/// </summary>
public sealed class CircleEvent
{
    public const int TitleMinLength = 3;
    public const int TitleMaxLength = 80;
    public const int DescriptionMaxLength = 1000;
    public const int CapacityMin = 2;
    public const int CapacityMax = 50;
    public const int MinutesMin = 30;
    public const int MinutesMax = 240;
    public const int MinuteStep = 15;
    public static readonly TimeSpan MinimumNotice = TimeSpan.FromHours(1);
    public static readonly TimeSpan MaximumLead = TimeSpan.FromDays(90);

    private CircleEvent()
    {
    }

    public Guid Id { get; private set; }

    public Guid CircleId { get; private set; }

    public Guid CreatedById { get; private set; }

    public string Title { get; private set; } = string.Empty;

    public string Description { get; private set; } = string.Empty;

    public DateTimeOffset StartAt { get; private set; }

    public DateTimeOffset EndAt { get; private set; }

    public int Capacity { get; private set; }

    public int ReservedCount { get; private set; }

    public CircleEventStatus Status { get; private set; }

    /// <summary>Goes up with every seat taken or given back and with cancellation.</summary>
    public int Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public DateTimeOffset? CancelledAt { get; private set; }

    public int SeatsLeft => Status == CircleEventStatus.Scheduled ? Capacity - ReservedCount : 0;

    public static CircleEvent Schedule(
        Guid id,
        Circle circle,
        Guid organizerId,
        string? title,
        string? description,
        DateTimeOffset startAt,
        int minutes,
        int capacity,
        DateTimeOffset now)
    {
        if (id == Guid.Empty)
        {
            throw new DomainException("event.ids_required", "An event needs an id.");
        }

        if (organizerId != circle.OrganizerId)
        {
            throw new DomainException("circle.not_organizer", "Only the circle's organizer schedules its events.");
        }

        var trimmed = title?.Trim() ?? string.Empty;
        if (trimmed.Length is < TitleMinLength or > TitleMaxLength || trimmed.Any(char.IsControl))
        {
            throw new DomainException("event.title_invalid", $"An event title has {TitleMinLength} to {TitleMaxLength} characters.");
        }

        var text = description?.Trim() ?? string.Empty;
        if (text.Length > DescriptionMaxLength)
        {
            throw new DomainException("event.description_invalid", $"An event description has at most {DescriptionMaxLength} characters.");
        }

        if (minutes is < MinutesMin or > MinutesMax || minutes % MinuteStep != 0)
        {
            throw new DomainException(
                "event.minutes_invalid",
                $"An event lasts {MinutesMin} to {MinutesMax} minutes in steps of {MinuteStep}.");
        }

        if (capacity is < CapacityMin or > CapacityMax)
        {
            throw new DomainException("event.capacity_invalid", $"An event has {CapacityMin} to {CapacityMax} seats.");
        }

        var start = startAt.ToUniversalTime();
        if (start.Ticks % TimeSpan.TicksPerMinute != 0 || start.Minute % MinuteStep != 0)
        {
            throw new DomainException("event.start_invalid", "Events start on a quarter hour.");
        }

        var at = now.ToUniversalTime();
        if (start < at + MinimumNotice || start > at + MaximumLead)
        {
            throw new DomainException(
                "event.start_invalid",
                $"Events start at least {MinimumNotice.TotalHours:0} hour and at most {MaximumLead.TotalDays:0} days ahead.");
        }

        return new CircleEvent
        {
            Id = id,
            CircleId = circle.Id,
            CreatedById = organizerId,
            Title = trimmed,
            Description = text,
            StartAt = start,
            EndAt = start.AddMinutes(minutes),
            Capacity = capacity,
            ReservedCount = 0,
            Status = CircleEventStatus.Scheduled,
            Version = 1,
            CreatedAt = at,
            UpdatedAt = at,
        };
    }

    public int Minutes => (int)(EndAt - StartAt).TotalMinutes;

    public bool HasStarted(DateTimeOffset now) => now.ToUniversalTime() >= StartAt;

    /// <summary>
    /// Takes a seat for <paramref name="memberId"/>, or gives back the seat they
    /// already hold (<c>null</c>: nothing changed). Membership of the circle is
    /// checked by the caller.
    /// </summary>
    public EventReservation? Reserve(Guid memberId, EventReservation? existing, DateTimeOffset now)
    {
        if (existing is { IsActive: true })
        {
            return null;
        }

        EnsureOpen(now);
        if (ReservedCount >= Capacity)
        {
            throw new DomainException("event.full", "Every seat of this event is taken.");
        }

        var at = now.ToUniversalTime();
        EventReservation reservation;
        if (existing is null)
        {
            reservation = EventReservation.Take(Id, memberId, at);
        }
        else
        {
            if (existing.EventId != Id || existing.MemberId != memberId)
            {
                throw new ArgumentException("The reservation belongs to another event or member.", nameof(existing));
            }

            existing.Retake(at);
            reservation = existing;
        }

        ReservedCount++;
        Touch(at);
        return reservation;
    }

    /// <summary>Gives a seat back before the event starts; giving it back twice changes nothing.</summary>
    public bool Release(EventReservation reservation, DateTimeOffset now)
    {
        if (reservation.EventId != Id)
        {
            throw new ArgumentException("The reservation belongs to another event.", nameof(reservation));
        }

        if (!reservation.IsActive)
        {
            return false;
        }

        if (Status == CircleEventStatus.Scheduled && HasStarted(now))
        {
            throw new DomainException("event.already_started", "The event has started; its seats are final.");
        }

        var at = now.ToUniversalTime();
        reservation.Cancel(at);
        ReservedCount--;
        Touch(at);
        return true;
    }

    /// <summary>
    /// Released when a member leaves the circle: their seat goes back to
    /// others while the event has not started yet.
    /// </summary>
    public bool ReleaseOnLeave(EventReservation reservation, DateTimeOffset now) =>
        Status == CircleEventStatus.Scheduled && !HasStarted(now) && Release(reservation, now);

    /// <summary>Cancels an event that has not started. Reservations stay as a record; no seat counts any more.</summary>
    public void Cancel(Guid organizerId, Guid circleOrganizerId, int expectedVersion, DateTimeOffset now)
    {
        if (organizerId != circleOrganizerId)
        {
            throw new DomainException("circle.not_organizer", "Only the circle's organizer cancels its events.");
        }

        if (expectedVersion != Version)
        {
            throw new DomainException("event.stale_version", "This event changed since you loaded it. Reload and try again.");
        }

        EnsureOpen(now);
        var at = now.ToUniversalTime();
        Status = CircleEventStatus.Cancelled;
        CancelledAt = at;
        Touch(at);
    }

    private void EnsureOpen(DateTimeOffset now)
    {
        if (Status == CircleEventStatus.Cancelled)
        {
            throw new DomainException("event.cancelled", "This event was cancelled.");
        }

        if (HasStarted(now))
        {
            throw new DomainException("event.already_started", "The event has started; its seats are final.");
        }
    }

    private void Touch(DateTimeOffset at)
    {
        Version++;
        UpdatedAt = at;
    }
}

public enum CircleEventStatus
{
    Scheduled,
    Cancelled,
}

public static class CircleEventStatuses
{
    public static string ToName(this CircleEventStatus status) => status switch
    {
        CircleEventStatus.Scheduled => "scheduled",
        CircleEventStatus.Cancelled => "cancelled",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    public static bool TryParse(string? value, out CircleEventStatus status)
    {
        foreach (var candidate in Enum.GetValues<CircleEventStatus>())
        {
            if (string.Equals(candidate.ToName(), value, StringComparison.Ordinal))
            {
                status = candidate;
                return true;
            }
        }

        status = default;
        return false;
    }
}

/// <summary>One member's seat at an event. A seat given back keeps its row; taking it again reuses it.</summary>
public sealed class EventReservation
{
    private EventReservation()
    {
    }

    public Guid EventId { get; private set; }

    public Guid MemberId { get; private set; }

    public DateTimeOffset ReservedAt { get; private set; }

    public DateTimeOffset? CancelledAt { get; private set; }

    public bool IsActive => CancelledAt is null;

    internal static EventReservation Take(Guid eventId, Guid memberId, DateTimeOffset at) => new()
    {
        EventId = eventId,
        MemberId = memberId,
        ReservedAt = at,
    };

    internal void Retake(DateTimeOffset at)
    {
        CancelledAt = null;
        ReservedAt = at;
    }

    internal void Cancel(DateTimeOffset at) => CancelledAt = at;
}
