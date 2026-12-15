using CircleShift.Application.Abstractions;
using CircleShift.Domain;
using CircleShift.Domain.Circles;
using CircleShift.Domain.Members;
using CircleShift.Domain.Skills;
using CircleShift.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CircleShift.Infrastructure.Circles;

/// <summary>
/// Circles, their members and event seats. A circle is invisible (404) to
/// anyone who blocked its organizer or was blocked by them; everyone else sees
/// it and its events. Only active members read the member list, and it leaves
/// out hidden profiles and people either side blocked. Seat changes run in one
/// transaction that locks the member's membership row (shared for seats, for
/// update when leaving) and then the event row, so the last seat goes to one
/// member and a member who leaves never keeps a future seat.
/// </summary>
public sealed class CircleService(CircleShiftDbContext db, IClock clock, ILogger<CircleService> logger)
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 50;

    private const int MaxAttempts = 4;

    public async Task<CircleView> CreateAsync(
        Guid organizerId,
        string? name,
        SkillCategory topic,
        string? description,
        CancellationToken cancellationToken = default)
    {
        var organizer = await db.Members.AsNoTracking().SingleOrDefaultAsync(member => member.Id == organizerId, cancellationToken)
            ?? throw new DomainException("circle.organizer_not_found", "No member with this id.");
        if (organizer.Visibility == ProfileVisibility.Hidden)
        {
            throw new DomainException("circle.profile_hidden", "Show your profile to members before hosting a circle.");
        }

        var (circle, membership) = Circle.Create(Guid.NewGuid(), organizerId, name, topic, description, clock.UtcNow);
        return await RunAsync(
            async () =>
            {
                if (await db.Circles.CountAsync(candidate => candidate.OrganizerId == organizerId, cancellationToken) >= Circle.MaxCirclesPerOrganizer)
                {
                    throw new DomainException("circle.limit_reached", $"An organizer hosts at most {Circle.MaxCirclesPerOrganizer} circles.");
                }

                if (await db.Circles.AnyAsync(candidate => candidate.NameKey == circle.NameKey, cancellationToken))
                {
                    throw NameTaken();
                }

                db.Circles.Add(circle);
                db.CircleMemberships.Add(membership);
                await db.SaveChangesAsync(cancellationToken);
                logger.LogInformation("Member {OrganizerId} created circle {CircleId}", organizerId, circle.Id);
                return await ViewAsync(organizerId, circle.Id, cancellationToken);
            },
            uniqueViolation: NameTaken,
            cancellationToken);
    }

    public async Task<CirclePage> ListAsync(Guid viewerId, SkillCategory? topic, bool mine, int? limit, int? offset, CancellationToken cancellationToken = default)
    {
        var (take, skip) = Paging(limit, offset);
        var circles = VisibleTo(viewerId);
        if (topic is { } wanted)
        {
            circles = circles.Where(circle => circle.Topic == wanted);
        }

        if (mine)
        {
            circles = circles.Where(circle =>
                db.CircleMemberships.Any(membership => membership.CircleId == circle.Id && membership.MemberId == viewerId && membership.LeftAt == null));
        }

        var total = await circles.CountAsync(cancellationToken);
        var ids = await circles
            .OrderBy(circle => circle.NameKey)
            .ThenBy(circle => circle.Id)
            .Skip(skip)
            .Take(take)
            .Select(circle => circle.Id)
            .ToListAsync(cancellationToken);
        var items = await ViewsAsync(viewerId, ids, cancellationToken);
        return new CirclePage(items, total, take, skip);
    }

    public async Task<CircleView> GetAsync(Guid viewerId, Guid circleId, CancellationToken cancellationToken = default) =>
        await ViewAsync(viewerId, circleId, cancellationToken);

    /// <summary>Joins a circle; <see cref="JoinResult.Joined"/> is false when the caller already was a member.</summary>
    public async Task<JoinResult> JoinAsync(Guid memberId, Guid circleId, CancellationToken cancellationToken = default) =>
        await RunAsync(
            async () =>
            {
                var circle = await VisibleTo(memberId).SingleOrDefaultAsync(candidate => candidate.Id == circleId, cancellationToken)
                    ?? throw CircleNotFound();
                var existing = await db.CircleMemberships.SingleOrDefaultAsync(
                    membership => membership.CircleId == circleId && membership.MemberId == memberId,
                    cancellationToken);
                var joined = circle.Join(memberId, existing, clock.UtcNow);
                if (joined is null)
                {
                    return new JoinResult(await ViewAsync(memberId, circleId, cancellationToken), false);
                }

                if (existing is null)
                {
                    db.CircleMemberships.Add(joined);
                }

                await db.SaveChangesAsync(cancellationToken);
                logger.LogInformation("Member {MemberId} joined circle {CircleId}", memberId, circleId);
                return new JoinResult(await ViewAsync(memberId, circleId, cancellationToken), true);
            },
            uniqueViolation: null,
            cancellationToken);

    /// <summary>Leaves a circle and gives back the member's seats at events that have not started.</summary>
    public async Task LeaveAsync(Guid memberId, Guid circleId, CancellationToken cancellationToken = default) =>
        await RunAsync(
            async () =>
            {
                var circle = await db.Circles.SingleOrDefaultAsync(candidate => candidate.Id == circleId, cancellationToken)
                    ?? throw CircleNotFound();
                await LockMembershipAsync(circleId, memberId, forUpdate: true, cancellationToken);
                var membership = await db.CircleMemberships.SingleOrDefaultAsync(
                    candidate => candidate.CircleId == circleId && candidate.MemberId == memberId,
                    cancellationToken);
                if (membership is null || !circle.Leave(membership, clock.UtcNow))
                {
                    return 0;
                }

                var now = clock.UtcNow;
                var seats = await db.EventReservations
                    .Where(reservation => reservation.MemberId == memberId && reservation.CancelledAt == null)
                    .Join(
                        db.CircleEvents.Where(item => item.CircleId == circleId && item.Status == CircleEventStatus.Scheduled && item.StartAt > now),
                        reservation => reservation.EventId,
                        item => item.Id,
                        (reservation, item) => item.Id)
                    .OrderBy(id => id)
                    .ToListAsync(cancellationToken);
                var released = 0;
                foreach (var eventId in seats)
                {
                    await LockEventAsync(eventId, cancellationToken);
                    var item = await db.CircleEvents.SingleAsync(candidate => candidate.Id == eventId, cancellationToken);
                    var reservation = await db.EventReservations.SingleAsync(
                        candidate => candidate.EventId == eventId && candidate.MemberId == memberId,
                        cancellationToken);
                    if (item.ReleaseOnLeave(reservation, now))
                    {
                        released++;
                    }
                }

                await db.SaveChangesAsync(cancellationToken);
                logger.LogInformation(
                    "Member {MemberId} left circle {CircleId}, {Released} seats given back",
                    memberId,
                    circleId,
                    released);
                return released;
            },
            uniqueViolation: null,
            cancellationToken);

    /// <summary>
    /// The circle's active members the viewer may see. Only active members
    /// read it; hidden profiles and blocked people (either side) are counted in
    /// <see cref="Roster.NotListed"/> instead of being named.
    /// </summary>
    public async Task<Roster> RosterAsync(Guid viewerId, Guid circleId, CancellationToken cancellationToken = default)
    {
        _ = await VisibleTo(viewerId).SingleOrDefaultAsync(circle => circle.Id == circleId, cancellationToken) ?? throw CircleNotFound();
        if (!await IsActiveMemberAsync(circleId, viewerId, cancellationToken))
        {
            throw new DomainException("circle.members_only", "Join the circle to see who else is in it.");
        }

        var active = db.CircleMemberships.AsNoTracking().Where(membership => membership.CircleId == circleId && membership.LeftAt == null);
        var total = await active.CountAsync(cancellationToken);
        var listed = await active
            .Join(db.Members.AsNoTracking(), membership => membership.MemberId, member => member.Id, (membership, member) => new { membership, member })
            .Where(row => row.member.Id == viewerId
                || (row.member.Visibility != ProfileVisibility.Hidden
                    && !db.MemberBlocks.Any(block =>
                        (block.BlockerId == viewerId && block.BlockedId == row.member.Id)
                        || (block.BlockerId == row.member.Id && block.BlockedId == viewerId))))
            .Select(row => new RosterEntry(row.member.Id, row.member.DisplayName, row.membership.Role, row.membership.JoinedAt))
            .ToListAsync(cancellationToken);
        var ordered = listed
            .OrderBy(entry => entry.Role == CircleRole.Organizer ? 0 : 1)
            .ThenBy(entry => entry.JoinedAt)
            .ThenBy(entry => entry.MemberId)
            .ToList();
        return new Roster(ordered, total - ordered.Count);
    }

    public async Task<EventView> ScheduleEventAsync(
        Guid organizerId,
        Guid circleId,
        string? title,
        string? description,
        DateTimeOffset startAt,
        int minutes,
        int capacity,
        CancellationToken cancellationToken = default)
    {
        var circle = await VisibleTo(organizerId).SingleOrDefaultAsync(candidate => candidate.Id == circleId, cancellationToken)
            ?? throw CircleNotFound();
        var scheduled = CircleEvent.Schedule(Guid.NewGuid(), circle, organizerId, title, description, startAt, minutes, capacity, clock.UtcNow);
        db.CircleEvents.Add(scheduled);
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Organizer {OrganizerId} scheduled event {EventId} in circle {CircleId}", organizerId, scheduled.Id, circleId);
        return await EventViewAsync(organizerId, scheduled.Id, cancellationToken);
    }

    public async Task<IReadOnlyList<EventView>> ListEventsAsync(Guid viewerId, Guid circleId, bool upcoming, int? limit, CancellationToken cancellationToken = default)
    {
        _ = await VisibleTo(viewerId).SingleOrDefaultAsync(circle => circle.Id == circleId, cancellationToken) ?? throw CircleNotFound();
        var (take, _) = Paging(limit, 0);
        var now = clock.UtcNow;
        var events = db.CircleEvents.AsNoTracking().Where(item => item.CircleId == circleId);
        events = upcoming
            ? events.Where(item => item.EndAt > now).OrderBy(item => item.StartAt).ThenBy(item => item.Id)
            : events.Where(item => item.EndAt <= now).OrderByDescending(item => item.StartAt).ThenByDescending(item => item.Id);
        var ids = await events.Take(take).Select(item => item.Id).ToListAsync(cancellationToken);
        var views = new List<EventView>(ids.Count);
        foreach (var id in ids)
        {
            views.Add(await EventViewAsync(viewerId, id, cancellationToken));
        }

        return views;
    }

    public Task<EventView> GetEventAsync(Guid viewerId, Guid eventId, CancellationToken cancellationToken = default) =>
        EventViewAsync(viewerId, eventId, cancellationToken);

    /// <summary>Takes a seat; <see cref="ReserveResult.Reserved"/> is false when the caller already held one.</summary>
    public async Task<ReserveResult> ReserveAsync(Guid memberId, Guid eventId, CancellationToken cancellationToken = default) =>
        await RunAsync(
            async () =>
            {
                var circleId = await VisibleEventCircleAsync(memberId, eventId, cancellationToken);
                await LockMembershipAsync(circleId, memberId, forUpdate: false, cancellationToken);
                if (!await IsActiveMemberAsync(circleId, memberId, cancellationToken))
                {
                    throw new DomainException("circle.members_only", "Join the circle before reserving a seat.");
                }

                await LockEventAsync(eventId, cancellationToken);
                var item = await db.CircleEvents.SingleAsync(candidate => candidate.Id == eventId, cancellationToken);
                var existing = await db.EventReservations.SingleOrDefaultAsync(
                    reservation => reservation.EventId == eventId && reservation.MemberId == memberId,
                    cancellationToken);
                var reservation = item.Reserve(memberId, existing, clock.UtcNow);
                if (reservation is null)
                {
                    return new ReserveResult(await EventViewAsync(memberId, eventId, cancellationToken), false);
                }

                if (existing is null)
                {
                    db.EventReservations.Add(reservation);
                }

                await db.SaveChangesAsync(cancellationToken);
                logger.LogInformation("Member {MemberId} reserved a seat at event {EventId}", memberId, eventId);
                return new ReserveResult(await EventViewAsync(memberId, eventId, cancellationToken), true);
            },
            uniqueViolation: null,
            cancellationToken);

    /// <summary>Gives the caller's seat back; does nothing when they hold none.</summary>
    public async Task<EventView> ReleaseAsync(Guid memberId, Guid eventId, CancellationToken cancellationToken = default) =>
        await RunAsync(
            async () =>
            {
                _ = await VisibleEventCircleAsync(memberId, eventId, cancellationToken);
                await LockEventAsync(eventId, cancellationToken);
                var item = await db.CircleEvents.SingleAsync(candidate => candidate.Id == eventId, cancellationToken);
                var reservation = await db.EventReservations.SingleOrDefaultAsync(
                    candidate => candidate.EventId == eventId && candidate.MemberId == memberId,
                    cancellationToken);
                if (reservation is not null && item.Release(reservation, clock.UtcNow))
                {
                    await db.SaveChangesAsync(cancellationToken);
                    logger.LogInformation("Member {MemberId} gave back a seat at event {EventId}", memberId, eventId);
                }

                return await EventViewAsync(memberId, eventId, cancellationToken);
            },
            uniqueViolation: null,
            cancellationToken);

    public async Task<EventView> CancelEventAsync(Guid organizerId, Guid eventId, int expectedVersion, CancellationToken cancellationToken = default) =>
        await RunAsync(
            async () =>
            {
                var circleId = await VisibleEventCircleAsync(organizerId, eventId, cancellationToken);
                await LockEventAsync(eventId, cancellationToken);
                var item = await db.CircleEvents.SingleAsync(candidate => candidate.Id == eventId, cancellationToken);
                var circleOrganizer = await db.Circles.Where(circle => circle.Id == circleId).Select(circle => circle.OrganizerId).SingleAsync(cancellationToken);
                item.Cancel(organizerId, circleOrganizer, expectedVersion, clock.UtcNow);
                await db.SaveChangesAsync(cancellationToken);
                logger.LogInformation("Organizer {OrganizerId} cancelled event {EventId}", organizerId, eventId);
                return await EventViewAsync(organizerId, eventId, cancellationToken);
            },
            uniqueViolation: null,
            cancellationToken,
            staleCode: "event.stale_version");

    /// <summary>Circles whose organizer and <paramref name="viewerId"/> have not blocked each other.</summary>
    private IQueryable<Circle> VisibleTo(Guid viewerId) =>
        db.Circles.Where(circle =>
            !db.MemberBlocks.Any(block =>
                (block.BlockerId == viewerId && block.BlockedId == circle.OrganizerId)
                || (block.BlockerId == circle.OrganizerId && block.BlockedId == viewerId)));

    private async Task<Guid> VisibleEventCircleAsync(Guid viewerId, Guid eventId, CancellationToken cancellationToken)
    {
        var circleId = await db.CircleEvents.AsNoTracking()
            .Where(item => item.Id == eventId)
            .Select(item => (Guid?)item.CircleId)
            .SingleOrDefaultAsync(cancellationToken);
        if (circleId is not { } id || !await VisibleTo(viewerId).AnyAsync(circle => circle.Id == id, cancellationToken))
        {
            throw EventNotFound();
        }

        return id;
    }

    private Task<bool> IsActiveMemberAsync(Guid circleId, Guid memberId, CancellationToken cancellationToken) =>
        db.CircleMemberships.AnyAsync(
            membership => membership.CircleId == circleId && membership.MemberId == memberId && membership.LeftAt == null,
            cancellationToken);

    private async Task<CircleView> ViewAsync(Guid viewerId, Guid circleId, CancellationToken cancellationToken) =>
        (await ViewsAsync(viewerId, [circleId], cancellationToken)).SingleOrDefault() ?? throw CircleNotFound();

    private async Task<List<CircleView>> ViewsAsync(Guid viewerId, IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        var circles = await VisibleTo(viewerId).AsNoTracking().Where(circle => ids.Contains(circle.Id)).ToListAsync(cancellationToken);
        var organizerIds = circles.Select(circle => circle.OrganizerId).Distinct().ToList();
        var organizers = await db.Members.AsNoTracking()
            .Where(member => organizerIds.Contains(member.Id))
            .Select(member => new { member.Id, member.DisplayName, member.Visibility })
            .ToDictionaryAsync(member => member.Id, cancellationToken);
        var counts = await db.CircleMemberships.AsNoTracking()
            .Where(membership => ids.Contains(membership.CircleId) && membership.LeftAt == null)
            .GroupBy(membership => membership.CircleId)
            .Select(group => new { group.Key, Count = group.Count() })
            .ToDictionaryAsync(group => group.Key, group => group.Count, cancellationToken);
        var roles = await db.CircleMemberships.AsNoTracking()
            .Where(membership => ids.Contains(membership.CircleId) && membership.MemberId == viewerId && membership.LeftAt == null)
            .ToDictionaryAsync(membership => membership.CircleId, membership => membership.Role, cancellationToken);
        var now = clock.UtcNow;
        var nextEvents = await db.CircleEvents.AsNoTracking()
            .Where(item => ids.Contains(item.CircleId) && item.Status == CircleEventStatus.Scheduled && item.StartAt > now)
            .GroupBy(item => item.CircleId)
            .Select(group => new { group.Key, Next = group.Min(item => item.StartAt) })
            .ToDictionaryAsync(group => group.Key, group => group.Next, cancellationToken);

        return [.. ids
            .Select(id => circles.SingleOrDefault(circle => circle.Id == id))
            .OfType<Circle>()
            .Select(circle =>
            {
                // A hidden organizer profile is not named, even on their own circle.
                var organizer = organizers.GetValueOrDefault(circle.OrganizerId);
                var organizerName = organizer is null || (organizer.Visibility == ProfileVisibility.Hidden && circle.OrganizerId != viewerId)
                    ? null
                    : organizer.DisplayName;
                return new CircleView(
                    circle,
                    organizerName,
                    counts.GetValueOrDefault(circle.Id),
                    roles.TryGetValue(circle.Id, out var role) ? role : null,
                    nextEvents.TryGetValue(circle.Id, out var next) ? next : null);
            })];
    }

    private async Task<EventView> EventViewAsync(Guid viewerId, Guid eventId, CancellationToken cancellationToken)
    {
        var circleId = await VisibleEventCircleAsync(viewerId, eventId, cancellationToken);
        var item = await db.CircleEvents.AsNoTracking().SingleAsync(candidate => candidate.Id == eventId, cancellationToken);
        var circle = await db.Circles.AsNoTracking().SingleAsync(candidate => candidate.Id == circleId, cancellationToken);
        var reserved = await db.EventReservations.AsNoTracking().AnyAsync(
            reservation => reservation.EventId == eventId && reservation.MemberId == viewerId && reservation.CancelledAt == null,
            cancellationToken);
        var isMember = await IsActiveMemberAsync(circleId, viewerId, cancellationToken);
        return new EventView(item, circle.Name, reserved, isMember, circle.OrganizerId == viewerId, item.HasStarted(clock.UtcNow));
    }

    private async Task LockMembershipAsync(Guid circleId, Guid memberId, bool forUpdate, CancellationToken cancellationToken)
    {
        if (!db.Database.IsRelational())
        {
            return;
        }

        if (forUpdate)
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM circle_memberships WHERE circle_id = {circleId} AND member_id = {memberId} FOR UPDATE",
                cancellationToken);
        }
        else
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM circle_memberships WHERE circle_id = {circleId} AND member_id = {memberId} FOR SHARE",
                cancellationToken);
        }
    }

    private async Task LockEventAsync(Guid eventId, CancellationToken cancellationToken)
    {
        if (db.Database.IsRelational())
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM circle_events WHERE id = {eventId} FOR UPDATE", cancellationToken);
        }
    }

    /// <summary>
    /// Runs <paramref name="work"/> in a transaction. Concurrency and unique-key
    /// conflicts (a parallel writer got there first) are retried on fresh data;
    /// when retries run out a stale version becomes <paramref name="staleCode"/>
    /// and a unique conflict <paramref name="uniqueViolation"/>.
    /// </summary>
    private async Task<T> RunAsync<T>(
        Func<Task<T>> work,
        Func<DomainException>? uniqueViolation,
        CancellationToken cancellationToken,
        string staleCode = "circle.busy")
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var strategy = db.Database.CreateExecutionStrategy();
                return await strategy.ExecuteAsync(async () =>
                {
                    db.ChangeTracker.Clear();
                    await using var transaction = db.Database.IsRelational()
                        ? await db.Database.BeginTransactionAsync(cancellationToken)
                        : null;
                    var result = await work();
                    if (transaction is not null)
                    {
                        await transaction.CommitAsync(cancellationToken);
                    }

                    return result;
                });
            }
            catch (DbUpdateConcurrencyException) when (attempt < MaxAttempts)
            {
                db.ChangeTracker.Clear();
            }
            catch (DbUpdateConcurrencyException)
            {
                throw new DomainException(staleCode, "Someone else changed this at the same moment. Try again.");
            }
            catch (DbUpdateException error) when (IsUniqueViolation(error) && uniqueViolation is null && attempt < MaxAttempts)
            {
                db.ChangeTracker.Clear();
            }
            catch (DbUpdateException error) when (IsUniqueViolation(error) && uniqueViolation is not null)
            {
                throw uniqueViolation();
            }
        }
    }

    private static (int Take, int Skip) Paging(int? limit, int? offset) =>
        (Math.Clamp(limit ?? DefaultPageSize, 1, MaxPageSize), Math.Max(offset ?? 0, 0));

    private static bool IsUniqueViolation(DbUpdateException error) =>
        error.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation };

    private static DomainException CircleNotFound() => new("circle.not_found", "No circle with this id.");

    private static DomainException EventNotFound() => new("event.not_found", "No event with this id.");

    private static DomainException NameTaken() => new("circle.name_taken", "Another circle already uses this name.");
}

public sealed record CircleView(Circle Circle, string? OrganizerName, int MemberCount, CircleRole? ViewerRole, DateTimeOffset? NextEventAt);

public sealed record CirclePage(IReadOnlyList<CircleView> Items, int Total, int Limit, int Offset);

public sealed record JoinResult(CircleView Circle, bool Joined);

public sealed record RosterEntry(Guid MemberId, string DisplayName, CircleRole Role, DateTimeOffset JoinedAt);

public sealed record Roster(IReadOnlyList<RosterEntry> Members, int NotListed);

public sealed record EventView(CircleEvent Event, string CircleName, bool ViewerReserved, bool ViewerIsMember, bool ViewerIsOrganizer, bool Started);

public sealed record ReserveResult(EventView Event, bool Reserved);
