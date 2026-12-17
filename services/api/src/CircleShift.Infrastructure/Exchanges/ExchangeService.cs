using CircleShift.Application.Abstractions;
using CircleShift.Domain;
using CircleShift.Domain.Availability;
using CircleShift.Domain.Exchanges;
using CircleShift.Domain.Members;
using CircleShift.Domain.Posts;
using CircleShift.Infrastructure.Observability;
using CircleShift.Infrastructure.Persistence;
using CircleShift.Infrastructure.Sessions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CircleShift.Infrastructure.Exchanges;

/// <summary>
/// Exchange invitations between two members. Only the two participants can
/// see an exchange; for everyone else it does not exist (404). Each step
/// checks the version the caller read, writes the new state and its audit
/// event in one save, and unanswered invitations expire on their own the
/// next time anyone looks at them.
/// </summary>
public sealed class ExchangeService(
    CircleShiftDbContext db,
    AvailabilityService availability,
    SessionService sessions,
    IClock clock,
    ILogger<ExchangeService> logger)
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 50;

    /// <summary>Unanswered invitations one member may have sent at once.</summary>
    public const int MaxProposedPerRequester = 20;

    public const int DefaultSuggestionDays = 14;
    public const int MaxSuggestionDays = 28;
    public const int DefaultSuggestionLimit = 10;
    public const int MaxSuggestionLimit = 20;

    /// <summary>Suggested slots start at least this far ahead, so nobody is offered a session in an hour.</summary>
    public static readonly TimeSpan MinimumNotice = TimeSpan.FromHours(12);

    public async Task<ExchangeView> InviteAsync(Guid requesterId, Guid postId, string? message, CancellationToken cancellationToken = default)
    {
        var post = await InvitablePosts(requesterId)
            .Where(candidate => candidate.Id == postId)
            .Select(candidate => new InvitedPost(candidate.Id, candidate.AuthorId, candidate.Kind, candidate.SessionMinutes))
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new DomainException("exchange.post_not_found", "No published post with this id.");

        var requesterVisibility = await db.Members.AsNoTracking()
            .Where(member => member.Id == requesterId)
            .Select(member => (ProfileVisibility?)member.Visibility)
            .SingleOrDefaultAsync(cancellationToken);
        if (requesterVisibility is null or ProfileVisibility.Hidden)
        {
            throw new DomainException(
                "exchange.profile_hidden",
                "Your profile is hidden. Make it visible to members so they know who is inviting them.");
        }

        var now = clock.UtcNow;
        var (exchange, created) = Exchange.Invite(Guid.NewGuid(), requesterId, post, message, now);

        await ExpireDueAsync(requesterId, cancellationToken);
        if (await db.Exchanges.AnyAsync(
                existing => existing.PostId == postId
                    && existing.RequesterId == requesterId
                    && (existing.Status == ExchangeStatus.Proposed
                        || existing.Status == ExchangeStatus.Accepted
                        || existing.Status == ExchangeStatus.Scheduled),
                cancellationToken))
        {
            throw AlreadyOpen();
        }

        var proposed = await db.Exchanges.CountAsync(
            existing => existing.RequesterId == requesterId && existing.Status == ExchangeStatus.Proposed,
            cancellationToken);
        if (proposed >= MaxProposedPerRequester)
        {
            throw new DomainException(
                "exchange.limit_reached",
                $"You have {MaxProposedPerRequester} unanswered invitations. Wait for answers or withdraw one first.");
        }

        db.Exchanges.Add(exchange);
        db.ExchangeEvents.Add(created);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (IsUniqueViolation(error))
        {
            // A parallel request for the same post landed first (ux_exchanges_open_per_post_requester).
            db.ChangeTracker.Clear();
            throw AlreadyOpen();
        }

        logger.LogInformation("Member {RequesterId} invited member {RecipientId} to exchange {ExchangeId}", requesterId, exchange.RecipientId, exchange.Id);
        return await RequireViewAsync(requesterId, exchange.Id, cancellationToken);
    }

    public async Task<ExchangeView?> FindAsync(Guid memberId, Guid exchangeId, CancellationToken cancellationToken = default)
    {
        await ExpireIfDueAsync(memberId, exchangeId, cancellationToken);
        return (await ToViewsAsync(Participating(memberId).Where(exchange => exchange.Id == exchangeId), cancellationToken)).SingleOrDefault();
    }

    /// <summary>The caller's exchanges, most recently changed first; <paramref name="role"/> narrows to sent or received.</summary>
    public async Task<ExchangePage> ListAsync(
        Guid memberId,
        ExchangeRole? role,
        ExchangeStatus? status,
        int? limit,
        int? offset,
        CancellationToken cancellationToken = default)
    {
        var take = limit ?? DefaultPageSize;
        var skip = offset ?? 0;
        if (take is < 1 or > MaxPageSize || skip < 0)
        {
            throw new DomainException("exchanges.paging_invalid", $"Use a limit of 1-{MaxPageSize} and an offset of 0 or more.");
        }

        await ExpireDueAsync(memberId, cancellationToken);

        var exchanges = role switch
        {
            ExchangeRole.Sent => db.Exchanges.AsNoTracking().Where(exchange => exchange.RequesterId == memberId),
            ExchangeRole.Received => db.Exchanges.AsNoTracking().Where(exchange => exchange.RecipientId == memberId),
            _ => Participating(memberId),
        };
        if (status is { } wanted)
        {
            exchanges = exchanges.Where(exchange => exchange.Status == wanted);
        }

        var total = await exchanges.CountAsync(cancellationToken);
        var items = await ToViewsAsync(
            exchanges.OrderByDescending(exchange => exchange.UpdatedAt).ThenByDescending(exchange => exchange.Id).Skip(skip).Take(take),
            cancellationToken);
        return new ExchangePage(items, total, take, skip);
    }

    public async Task<ExchangeView> AcceptAsync(Guid memberId, Guid exchangeId, int expectedVersion, CancellationToken cancellationToken = default)
    {
        var exchange = await LoadForChangeAsync(memberId, exchangeId, cancellationToken);
        // A block placed after the invitation stops it from going further, without saying who blocked whom.
        if (exchange.Status == ExchangeStatus.Proposed && await BlockedAsync(exchange.RequesterId, exchange.RecipientId, cancellationToken))
        {
            throw BlockRefusal(CircleShiftTelemetry.Surfaces.ExchangeAccept, exchange.Id, "This invitation can no longer be accepted.");
        }

        return await ApplyAsync(memberId, exchange, exchange.Accept(memberId, expectedVersion, clock.UtcNow), cancellationToken);
    }

    public async Task<ExchangeView> DeclineAsync(Guid memberId, Guid exchangeId, int expectedVersion, string? reason, CancellationToken cancellationToken = default)
    {
        var exchange = await LoadForChangeAsync(memberId, exchangeId, cancellationToken);
        return await ApplyAsync(memberId, exchange, exchange.Decline(memberId, expectedVersion, reason, clock.UtcNow), cancellationToken);
    }

    public async Task<ExchangeView> CancelAsync(Guid memberId, Guid exchangeId, int expectedVersion, string? reason, CancellationToken cancellationToken = default)
    {
        var exchange = await LoadForChangeAsync(memberId, exchangeId, cancellationToken);
        var wasScheduled = exchange.Status == ExchangeStatus.Scheduled;
        var step = exchange.Cancel(memberId, expectedVersion, reason, clock.UtcNow);
        if (wasScheduled)
        {
            // The booked session goes with the exchange and frees both members' time, in the same save.
            await sessions.CancelForExchangeAsync(memberId, exchange.Id, cancellationToken);
        }

        return await ApplyAsync(memberId, exchange, step, cancellationToken);
    }

    /// <summary>The audit trail, oldest first. Participants only.</summary>
    public async Task<IReadOnlyList<ExchangeEventView>> EventsAsync(Guid memberId, Guid exchangeId, CancellationToken cancellationToken = default)
    {
        await ExpireIfDueAsync(memberId, exchangeId, cancellationToken);
        if (!await Participating(memberId).AnyAsync(exchange => exchange.Id == exchangeId, cancellationToken))
        {
            throw NotFound();
        }

        var events = await db.ExchangeEvents.AsNoTracking()
            .Where(item => item.ExchangeId == exchangeId)
            .OrderBy(item => item.Version)
            .ToListAsync(cancellationToken);
        return [.. events.Select(item => new ExchangeEventView(item.Version, item.ActorId, item.FromStatus, item.ToStatus, item.Reason, item.OccurredAt))];
    }

    /// <summary>
    /// Tentative session slots where both participants' weekly availability
    /// overlaps, from <see cref="MinimumNotice"/> from now up to
    /// <paramref name="days"/> ahead. Nothing is booked; the windows
    /// themselves stay private.
    /// </summary>
    public async Task<SlotSuggestions> SuggestSlotsAsync(
        Guid memberId,
        Guid exchangeId,
        int? days,
        int? limit,
        CancellationToken cancellationToken = default)
    {
        var horizonDays = days ?? DefaultSuggestionDays;
        var take = limit ?? DefaultSuggestionLimit;
        if (horizonDays is < 1 or > MaxSuggestionDays || take is < 1 or > MaxSuggestionLimit)
        {
            throw new DomainException(
                "exchange.suggestions_invalid",
                $"Use days of 1-{MaxSuggestionDays} and a limit of 1-{MaxSuggestionLimit}.");
        }

        var exchange = await FindAsync(memberId, exchangeId, cancellationToken) ?? throw NotFound();
        if (!exchange.Status.IsOpen())
        {
            throw new DomainException("exchange.invalid_transition", $"A {exchange.Status.ToName()} exchange has no slots to plan.");
        }

        // Suggestions are built from both members' private weekly windows; after a block neither side learns the other's free time.
        if (await BlockedAsync(exchange.Requester.Id, exchange.Recipient.Id, cancellationToken))
        {
            throw BlockRefusal(CircleShiftTelemetry.Surfaces.ExchangeSlots, exchange.Id, "This exchange can no longer be scheduled.");
        }

        var now = clock.UtcNow;
        var from = now + MinimumNotice;
        var to = now + TimeSpan.FromDays(horizonDays);
        var requesterWindows = await availability.LoadAsync(exchange.Requester.Id, cancellationToken);
        var recipientWindows = await availability.LoadAsync(exchange.Recipient.Id, cancellationToken);
        var requesterZone = await ZoneOfAsync(exchange.Requester.Id, requesterWindows, cancellationToken);
        var recipientZone = await ZoneOfAsync(exchange.Recipient.Id, recipientWindows, cancellationToken);

        var shared = AvailabilityCalendar.Intersect(
            AvailabilityCalendar.Expand(requesterWindows, from, to),
            AvailabilityCalendar.Expand(recipientWindows, from, to));
        var slots = AvailabilityCalendar.SuggestSlots(shared, exchange.SessionMinutes, from, take);

        return new SlotSuggestions(
            exchange.SessionMinutes,
            from,
            to,
            new ParticipantZone(exchange.Requester.Id, requesterZone, requesterWindows.Count > 0),
            new ParticipantZone(exchange.Recipient.Id, recipientZone, recipientWindows.Count > 0),
            slots);
    }

    /// <summary>Expires every overdue invitation the member takes part in. Returns how many expired.</summary>
    public async Task<int> ExpireDueAsync(Guid memberId, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        var due = await db.Exchanges
            .Where(exchange => (exchange.RequesterId == memberId || exchange.RecipientId == memberId)
                && exchange.Status == ExchangeStatus.Proposed
                && exchange.ExpiresAt <= now)
            .ToListAsync(cancellationToken);
        return await ExpireAsync(due, now, cancellationToken);
    }

    private async Task ExpireIfDueAsync(Guid memberId, Guid exchangeId, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var due = await Participating(memberId, tracked: true)
            .Where(exchange => exchange.Id == exchangeId && exchange.Status == ExchangeStatus.Proposed && exchange.ExpiresAt <= now)
            .ToListAsync(cancellationToken);
        await ExpireAsync(due, now, cancellationToken);
    }

    private async Task<int> ExpireAsync(List<Exchange> due, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (due.Count == 0)
        {
            return 0;
        }

        foreach (var exchange in due)
        {
            if (exchange.ExpireIfDue(now) is { } expired)
            {
                db.ExchangeEvents.Add(expired);
            }
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception error) when (error is DbUpdateConcurrencyException || (error is DbUpdateException update && IsUniqueViolation(update)))
        {
            // Someone else expired or answered them at the same moment; their write stands.
            db.ChangeTracker.Clear();
            return 0;
        }

        db.ChangeTracker.Clear();
        logger.LogInformation("Expired {Count} unanswered exchange invitations", due.Count);
        return due.Count;
    }

    private async Task<Exchange> LoadForChangeAsync(Guid memberId, Guid exchangeId, CancellationToken cancellationToken)
    {
        await ExpireIfDueAsync(memberId, exchangeId, cancellationToken);
        return await Participating(memberId, tracked: true).SingleOrDefaultAsync(exchange => exchange.Id == exchangeId, cancellationToken)
            ?? throw NotFound();
    }

    private async Task<ExchangeView> ApplyAsync(Guid memberId, Exchange exchange, ExchangeEvent step, CancellationToken cancellationToken)
    {
        db.ExchangeEvents.Add(step);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception error) when (error is DbUpdateConcurrencyException || (error is DbUpdateException update && IsUniqueViolation(update)))
        {
            // Another request moved the exchange between our read and our write.
            db.ChangeTracker.Clear();
            throw new DomainException("exchange.stale_version", "This exchange changed since you loaded it. Reload and try again.");
        }

        logger.LogInformation(
            "Member {MemberId} moved exchange {ExchangeId} from {From} to {To}",
            memberId,
            exchange.Id,
            step.FromStatus?.ToName(),
            step.ToStatus.ToName());
        db.ChangeTracker.Clear();
        return await RequireViewAsync(memberId, exchange.Id, cancellationToken);
    }

    /// <summary>Published posts by someone else whose profile the member may see, with no block either way.</summary>
    private IQueryable<Post> InvitablePosts(Guid requesterId) =>
        db.Posts.AsNoTracking().Where(post =>
            post.Status == PostStatus.Published
            && db.Members.Any(author => author.Id == post.AuthorId && author.Visibility != ProfileVisibility.Hidden)
            && !db.MemberBlocks.Any(block =>
                (block.BlockerId == requesterId && block.BlockedId == post.AuthorId)
                || (block.BlockerId == post.AuthorId && block.BlockedId == requesterId)));

    private IQueryable<Exchange> Participating(Guid memberId, bool tracked = false)
    {
        var exchanges = tracked ? db.Exchanges : db.Exchanges.AsNoTracking();
        return exchanges.Where(exchange => exchange.RequesterId == memberId || exchange.RecipientId == memberId);
    }

    private Task<bool> BlockedAsync(Guid first, Guid second, CancellationToken cancellationToken) =>
        db.MemberBlocks.AnyAsync(
            block => (block.BlockerId == first && block.BlockedId == second) || (block.BlockerId == second && block.BlockedId == first),
            cancellationToken);

    /// <summary>Counts and logs a refusal caused by a block (ids and surface only), without saying who blocked whom.</summary>
    private DomainException BlockRefusal(string surface, Guid exchangeId, string message)
    {
        CircleShiftTelemetry.BlockRefused(surface);
        logger.LogInformation("Block refused {Surface} on exchange {ExchangeId}", surface, exchangeId);
        return new DomainException("exchange.unavailable", message);
    }

    private async Task<string> ZoneOfAsync(Guid memberId, List<AvailabilityWindow> windows, CancellationToken cancellationToken) =>
        windows.Count > 0
            ? windows[0].TimeZoneId
            : await db.Members.AsNoTracking().Where(member => member.Id == memberId).Select(member => member.TimeZoneId).SingleAsync(cancellationToken);

    private async Task<ExchangeView> RequireViewAsync(Guid memberId, Guid exchangeId, CancellationToken cancellationToken) =>
        (await ToViewsAsync(Participating(memberId).Where(exchange => exchange.Id == exchangeId), cancellationToken)).Single();

    /// <summary>Loads the paged exchanges, then the participants' names and post titles.</summary>
    private async Task<List<ExchangeView>> ToViewsAsync(IQueryable<Exchange> exchanges, CancellationToken cancellationToken)
    {
        var page = await exchanges.ToListAsync(cancellationToken);
        if (page.Count == 0)
        {
            return [];
        }

        var memberIds = page.SelectMany(exchange => new[] { exchange.RequesterId, exchange.RecipientId }).Distinct().ToList();
        var postIds = page.Select(exchange => exchange.PostId).Distinct().ToList();
        var names = await db.Members.AsNoTracking()
            .Where(member => memberIds.Contains(member.Id))
            .ToDictionaryAsync(member => member.Id, member => member.DisplayName, cancellationToken);
        var posts = await db.Posts.AsNoTracking()
            .Where(post => postIds.Contains(post.Id))
            .ToDictionaryAsync(post => post.Id, cancellationToken);

        return [.. page.Select(exchange =>
        {
            var post = posts[exchange.PostId];
            return new ExchangeView(
                exchange.Id,
                exchange.Status,
                exchange.Version,
                new ExchangePost(post.Id, post.Kind, post.Title),
                new ExchangeParticipant(exchange.RequesterId, names[exchange.RequesterId]),
                new ExchangeParticipant(exchange.RecipientId, names[exchange.RecipientId]),
                exchange.ProviderId,
                exchange.SessionMinutes,
                exchange.Message,
                exchange.CreatedAt,
                exchange.UpdatedAt,
                exchange.ExpiresAt,
                exchange.RespondedAt);
        })];
    }

    private static bool IsUniqueViolation(DbUpdateException error) =>
        error.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation };

    private static DomainException NotFound() => new("exchange.not_found", "No exchange with this id.");

    private static DomainException AlreadyOpen() =>
        new("exchange.already_open", "You already have an open invitation for this post.");
}

public enum ExchangeRole
{
    Sent,
    Received,
}

public sealed record ExchangeParticipant(Guid Id, string DisplayName);

public sealed record ExchangePost(Guid Id, PostKind Kind, string Title);

public sealed record ExchangeView(
    Guid Id,
    ExchangeStatus Status,
    int Version,
    ExchangePost Post,
    ExchangeParticipant Requester,
    ExchangeParticipant Recipient,
    Guid ProviderId,
    int SessionMinutes,
    string Message,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? RespondedAt);

public sealed record ExchangeEventView(
    int Version,
    Guid? ActorId,
    ExchangeStatus? FromStatus,
    ExchangeStatus ToStatus,
    string? Reason,
    DateTimeOffset OccurredAt);

public sealed record ExchangePage(IReadOnlyList<ExchangeView> Items, int Total, int Limit, int Offset);

public sealed record ParticipantZone(Guid MemberId, string TimeZoneId, bool HasAvailability);

public sealed record SlotSuggestions(
    int SessionMinutes,
    DateTimeOffset From,
    DateTimeOffset To,
    ParticipantZone Requester,
    ParticipantZone Recipient,
    IReadOnlyList<AvailabilityInterval> Slots);
