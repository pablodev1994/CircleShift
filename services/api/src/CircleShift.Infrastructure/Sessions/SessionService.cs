using CircleShift.Application.Abstractions;
using CircleShift.Domain;
using CircleShift.Domain.Availability;
using CircleShift.Domain.Credits;
using CircleShift.Domain.Exchanges;
using CircleShift.Domain.Sessions;
using CircleShift.Infrastructure.Credits;
using CircleShift.Infrastructure.Exchanges;
using CircleShift.Infrastructure.Observability;
using CircleShift.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CircleShift.Infrastructure.Sessions;

/// <summary>
/// Booking the session of an accepted exchange. Only the two participants can
/// schedule or see a session (anyone else gets 404). Scheduling runs in one
/// transaction that locks both members' rows, re-checks that the slot sits in
/// both weekly availabilities and that neither member is already booked then,
/// and saves the session, both bookings and the exchange's scheduled step
/// together. The database's exclusion constraint on bookings is the last
/// line: two overlapping bookings of one member can never both commit.
/// </summary>
public sealed class SessionService(
    CircleShiftDbContext db,
    AvailabilityService availability,
    IClock clock,
    ILogger<SessionService> logger)
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 50;

    public async Task<SessionView> ScheduleAsync(
        Guid memberId,
        Guid exchangeId,
        int expectedExchangeVersion,
        DateTimeOffset start,
        CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        var strategy = db.Database.CreateExecutionStrategy();
        var sessionId = await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(cancellationToken)
                : null;

            var exchange = await db.Exchanges
                .SingleOrDefaultAsync(
                    candidate => candidate.Id == exchangeId && (candidate.RequesterId == memberId || candidate.RecipientId == memberId),
                    cancellationToken)
                ?? throw new DomainException("exchange.not_found", "No exchange with this id.");

            // Lock both members in a fixed order, so two bookings (or a booking and a settlement) touching the same member run one after the other.
            await LedgerQueries.LockMembersAsync(db, exchange.RequesterId, exchange.RecipientId, cancellationToken);

            if (await BlockedAsync(exchange.RequesterId, exchange.RecipientId, cancellationToken))
            {
                CircleShiftTelemetry.BlockRefused(CircleShiftTelemetry.Surfaces.SessionBook);
                logger.LogInformation("Block refused {Surface} on exchange {ExchangeId}", CircleShiftTelemetry.Surfaces.SessionBook, exchange.Id);
                throw new DomainException("exchange.unavailable", "This exchange can no longer be scheduled.");
            }

            var (session, scheduled) = ExchangeSession.Schedule(Guid.NewGuid(), exchange, memberId, expectedExchangeVersion, start, now);

            if (!await InsideSharedAvailabilityAsync(exchange, session.StartAt, session.EndAt, cancellationToken))
            {
                throw new DomainException(
                    "session.outside_availability",
                    "This time is not inside both members' weekly availability. Pick one of the suggested slots.");
            }

            if (await BookedAsync([session.ProviderId, session.LearnerId], session.StartAt, session.EndAt, cancellationToken))
            {
                throw Conflict();
            }

            // The learner's free credits must cover this session on top of the ones already booked.
            Wallet.RequireAffordable(
                await LedgerQueries.BalanceAsync(db, session.LearnerId, cancellationToken),
                await LedgerQueries.HeldAsync(db, session.LearnerId, cancellationToken),
                session.Minutes);

            db.Sessions.Add(session);
            db.ExchangeEvents.Add(scheduled);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                if (transaction is not null)
                {
                    await transaction.CommitAsync(cancellationToken);
                }
            }
            catch (DbUpdateException error) when (SqlState(error) == Npgsql.PostgresErrorCodes.ExclusionViolation)
            {
                throw Conflict();
            }
            catch (Exception error) when (error is DbUpdateConcurrencyException || (error is DbUpdateException update && SqlState(update) == Npgsql.PostgresErrorCodes.UniqueViolation))
            {
                // The exchange moved on (or got its session) between our read and our write.
                throw new DomainException("exchange.stale_version", "This exchange changed since you loaded it. Reload and try again.");
            }

            return session.Id;
        });

        db.ChangeTracker.Clear();
        logger.LogInformation("Member {MemberId} scheduled session {SessionId} for exchange {ExchangeId}", memberId, sessionId, exchangeId);
        return await RequireViewAsync(memberId, sessionId, cancellationToken);
    }

    public async Task<SessionView?> FindAsync(Guid memberId, Guid sessionId, CancellationToken cancellationToken = default) =>
        (await ToViewsAsync(memberId, Participating(memberId).Where(session => session.Id == sessionId), cancellationToken)).SingleOrDefault();

    /// <summary>The caller's sessions, soonest first; optionally for one exchange or in one status.</summary>
    public async Task<SessionPage> ListAsync(
        Guid memberId,
        Guid? exchangeId,
        SessionStatus? status,
        int? limit,
        int? offset,
        CancellationToken cancellationToken = default)
    {
        var take = limit ?? DefaultPageSize;
        var skip = offset ?? 0;
        if (take is < 1 or > MaxPageSize || skip < 0)
        {
            throw new DomainException("sessions.paging_invalid", $"Use a limit of 1-{MaxPageSize} and an offset of 0 or more.");
        }

        var sessions = Participating(memberId);
        if (exchangeId is { } wantedExchange)
        {
            sessions = sessions.Where(session => session.ExchangeId == wantedExchange);
        }

        if (status is { } wantedStatus)
        {
            sessions = sessions.Where(session => session.Status == wantedStatus);
        }

        var total = await sessions.CountAsync(cancellationToken);
        var items = await ToViewsAsync(
            memberId,
            sessions.OrderBy(session => session.StartAt).ThenBy(session => session.Id).Skip(skip).Take(take),
            cancellationToken);
        return new SessionPage(items, total, take, skip);
    }

    /// <summary>
    /// Cancels the scheduled session of an exchange the caller is cancelling,
    /// in the caller's unit of work (nothing is saved here). Returns false when
    /// the exchange has no live session.
    /// </summary>
    internal async Task<bool> CancelForExchangeAsync(Guid memberId, Guid exchangeId, CancellationToken cancellationToken)
    {
        var session = await db.Sessions
            .Include(candidate => candidate.Bookings)
            .SingleOrDefaultAsync(candidate => candidate.ExchangeId == exchangeId && candidate.Status == SessionStatus.Scheduled, cancellationToken);
        if (session is null)
        {
            return false;
        }

        session.Cancel(memberId, clock.UtcNow);
        return true;
    }

    private async Task<bool> InsideSharedAvailabilityAsync(Exchange exchange, DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken)
    {
        var shared = AvailabilityCalendar.Intersect(
            AvailabilityCalendar.Expand(await availability.LoadAsync(exchange.RequesterId, cancellationToken), start, end),
            AvailabilityCalendar.Expand(await availability.LoadAsync(exchange.RecipientId, cancellationToken), start, end));
        return shared.Any(interval => interval.Start <= start && interval.End >= end);
    }

    private Task<bool> BookedAsync(Guid[] memberIds, DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken) =>
        db.SessionBookings.AnyAsync(
            booking => memberIds.Contains(booking.MemberId)
                && booking.ReleasedAt == null
                && booking.StartAt < end
                && start < booking.EndAt,
            cancellationToken);

    private Task<bool> BlockedAsync(Guid first, Guid second, CancellationToken cancellationToken) =>
        db.MemberBlocks.AnyAsync(
            block => (block.BlockerId == first && block.BlockedId == second) || (block.BlockerId == second && block.BlockedId == first),
            cancellationToken);

    private IQueryable<ExchangeSession> Participating(Guid memberId) =>
        db.Sessions.AsNoTracking().Where(session => session.ProviderId == memberId || session.LearnerId == memberId);

    private async Task<SessionView> RequireViewAsync(Guid memberId, Guid sessionId, CancellationToken cancellationToken) =>
        (await ToViewsAsync(memberId, Participating(memberId).Where(session => session.Id == sessionId), cancellationToken)).Single();

    /// <summary>Loads the page with its confirmations, then the participants' names and zones and any settlement journals.</summary>
    private async Task<List<SessionView>> ToViewsAsync(Guid memberId, IQueryable<ExchangeSession> sessions, CancellationToken cancellationToken)
    {
        var page = await sessions.Include(session => session.Confirmations).ToListAsync(cancellationToken);
        if (page.Count == 0)
        {
            return [];
        }

        var memberIds = page.SelectMany(session => new[] { session.ProviderId, session.LearnerId }).Distinct().ToList();
        var members = await db.Members.AsNoTracking()
            .Where(member => memberIds.Contains(member.Id))
            .Select(member => new { member.Id, member.DisplayName, member.TimeZoneId })
            .ToListAsync(cancellationToken);
        // Show times in the zone each member plans their week in, falling back to the profile zone (as slot suggestions do).
        var windowZones = await db.AvailabilityWindows.AsNoTracking()
            .Where(window => memberIds.Contains(window.MemberId))
            .Select(window => new { window.MemberId, window.TimeZoneId })
            .Distinct()
            .ToListAsync(cancellationToken);
        var sessionIds = page.Select(session => session.Id).ToList();
        var settlements = await db.CreditJournals.AsNoTracking()
            .Where(journal => journal.SessionId != null && sessionIds.Contains(journal.SessionId.Value))
            .Select(journal => new { SessionId = journal.SessionId!.Value, journal.Id, journal.PostedAt })
            .ToDictionaryAsync(journal => journal.SessionId, journal => new SessionSettlementView(journal.Id, journal.PostedAt), cancellationToken);
        var people = members.ToDictionary(
            member => member.Id,
            member => new SessionParticipant(
                member.Id,
                member.DisplayName,
                windowZones.FirstOrDefault(zone => zone.MemberId == member.Id)?.TimeZoneId ?? member.TimeZoneId));

        return [.. page.Select(session => new SessionView(
            session.Id,
            session.ExchangeId,
            session.Status,
            session.Revision,
            people[session.ProviderId],
            people[session.LearnerId],
            session.StartAt,
            session.EndAt,
            session.Minutes,
            session.ScheduledById,
            [.. session.Confirmations.OrderBy(confirmation => confirmation.ConfirmedAt).Select(confirmation => new SessionConfirmationView(confirmation.MemberId, confirmation.ConfirmedAt))],
            session.HasConfirmed(memberId),
            session.CreatedAt,
            session.CompletedAt,
            session.CancelledAt,
            settlements.GetValueOrDefault(session.Id)))];
    }

    private static string? SqlState(DbUpdateException error) => (error.InnerException as Npgsql.PostgresException)?.SqlState;

    private static DomainException Conflict() =>
        new("session.conflict", "One of you already has a session booked at this time. Pick another slot.");
}

public sealed record SessionParticipant(Guid Id, string DisplayName, string TimeZoneId);

public sealed record SessionConfirmationView(Guid MemberId, DateTimeOffset ConfirmedAt);

/// <summary>The journal that settled a completed session.</summary>
public sealed record SessionSettlementView(Guid JournalId, DateTimeOffset PostedAt);

public sealed record SessionView(
    Guid Id,
    Guid ExchangeId,
    SessionStatus Status,
    int Revision,
    SessionParticipant Provider,
    SessionParticipant Learner,
    DateTimeOffset StartAt,
    DateTimeOffset EndAt,
    int Minutes,
    Guid ScheduledById,
    IReadOnlyList<SessionConfirmationView> Confirmations,
    bool ConfirmedByMe,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset? CancelledAt,
    SessionSettlementView? Settlement);

public sealed record SessionPage(IReadOnlyList<SessionView> Items, int Total, int Limit, int Offset);
