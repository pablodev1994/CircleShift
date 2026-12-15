using CircleShift.Domain.Skills;

namespace CircleShift.Domain.Circles;

/// <summary>
/// A public topic group hosted by an organizer (a coordinator or admin, see
/// <c>docs/product/personas.md</c>). Members join and leave freely; the
/// organizer stays a member for as long as the circle exists and is the only
/// one who schedules its events.
/// </summary>
public sealed class Circle
{
    public const int NameMinLength = 3;
    public const int NameMaxLength = 80;
    public const int DescriptionMaxLength = 1000;

    /// <summary>How many circles one organizer may host, so a single account cannot flood the list.</summary>
    public const int MaxCirclesPerOrganizer = 10;

    private Circle()
    {
    }

    public Guid Id { get; private set; }

    public Guid OrganizerId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    /// <summary>The name trimmed and lower-cased; unique, so two circles never share a name.</summary>
    public string NameKey { get; private set; } = string.Empty;

    public SkillCategory Topic { get; private set; }

    public string Description { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    public static (Circle Circle, CircleMembership Organizer) Create(
        Guid id,
        Guid organizerId,
        string? name,
        SkillCategory topic,
        string? description,
        DateTimeOffset now)
    {
        if (id == Guid.Empty || organizerId == Guid.Empty)
        {
            throw new DomainException("circle.ids_required", "A circle needs an id and an organizer.");
        }

        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length is < NameMinLength or > NameMaxLength)
        {
            throw new DomainException(
                "circle.name_invalid",
                $"A circle name has {NameMinLength} to {NameMaxLength} characters.");
        }

        if (trimmed.Any(char.IsControl))
        {
            throw new DomainException("circle.name_invalid", "A circle name cannot contain control characters.");
        }

        if (!Enum.IsDefined(topic))
        {
            throw new DomainException("circle.topic_invalid", "Choose one of the catalog categories as the topic.");
        }

        var text = description?.Trim() ?? string.Empty;
        if (text.Length > DescriptionMaxLength)
        {
            throw new DomainException(
                "circle.description_invalid",
                $"A circle description has at most {DescriptionMaxLength} characters.");
        }

        var at = now.ToUniversalTime();
        var circle = new Circle
        {
            Id = id,
            OrganizerId = organizerId,
            Name = trimmed,
            NameKey = KeyFor(trimmed),
            Topic = topic,
            Description = text,
            CreatedAt = at,
        };
        return (circle, CircleMembership.Start(id, organizerId, CircleRole.Organizer, at));
    }

    public static string KeyFor(string name) => name.Trim().ToLowerInvariant();

    /// <summary>
    /// Adds <paramref name="memberId"/>, or brings a former member back. Returns
    /// <c>null</c> when they are already a member (joining twice changes nothing).
    /// </summary>
    public CircleMembership? Join(Guid memberId, CircleMembership? existing, DateTimeOffset now)
    {
        if (memberId == Guid.Empty)
        {
            throw new DomainException("circle.ids_required", "Joining needs a member.");
        }

        if (existing is null)
        {
            return CircleMembership.Start(Id, memberId, CircleRole.Member, now);
        }

        if (existing.CircleId != Id || existing.MemberId != memberId)
        {
            throw new ArgumentException("The membership belongs to another circle or member.", nameof(existing));
        }

        return existing.Rejoin(now) ? existing : null;
    }

    /// <summary>Ends a membership; leaving twice changes nothing. The organizer cannot leave their own circle.</summary>
    public bool Leave(CircleMembership membership, DateTimeOffset now)
    {
        if (membership.CircleId != Id)
        {
            throw new ArgumentException("The membership belongs to another circle.", nameof(membership));
        }

        if (membership.MemberId == OrganizerId)
        {
            throw new DomainException(
                "circle.organizer_cannot_leave",
                "The organizer hosts the circle and cannot leave it.");
        }

        return membership.End(now);
    }
}

public enum CircleRole
{
    Organizer,
    Member,
}

public static class CircleRoles
{
    public static string ToName(this CircleRole role) => role switch
    {
        CircleRole.Organizer => "organizer",
        CircleRole.Member => "member",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, null),
    };

    public static bool TryParse(string? value, out CircleRole role)
    {
        foreach (var candidate in Enum.GetValues<CircleRole>())
        {
            if (string.Equals(candidate.ToName(), value, StringComparison.Ordinal))
            {
                role = candidate;
                return true;
            }
        }

        role = default;
        return false;
    }
}

/// <summary>
/// One member's place in a circle. The row is kept when they leave
/// (<see cref="LeftAt"/>), so a member who comes back reuses it and the
/// activity metrics can tell joins from returns.
/// </summary>
public sealed class CircleMembership
{
    private CircleMembership()
    {
    }

    public Guid CircleId { get; private set; }

    public Guid MemberId { get; private set; }

    public CircleRole Role { get; private set; }

    public DateTimeOffset JoinedAt { get; private set; }

    public DateTimeOffset? LeftAt { get; private set; }

    public bool IsActive => LeftAt is null;

    internal static CircleMembership Start(Guid circleId, Guid memberId, CircleRole role, DateTimeOffset now) => new()
    {
        CircleId = circleId,
        MemberId = memberId,
        Role = role,
        JoinedAt = now.ToUniversalTime(),
    };

    internal bool Rejoin(DateTimeOffset now)
    {
        if (IsActive)
        {
            return false;
        }

        LeftAt = null;
        JoinedAt = now.ToUniversalTime();
        return true;
    }

    internal bool End(DateTimeOffset now)
    {
        if (!IsActive)
        {
            return false;
        }

        LeftAt = now.ToUniversalTime();
        return true;
    }
}
