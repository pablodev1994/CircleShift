using CircleShift.Application.Abstractions;
using CircleShift.Domain;
using CircleShift.Domain.Sessions;
using CircleShift.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CircleShift.Infrastructure.Credits;

/// <summary>
/// Completion and settlement of booked sessions. A participant's confirmation,
/// the session's move to completed, the exchange's completed step and the
/// balanced credit journal are saved in one transaction that holds both
/// members' rows and the session row, so two members confirming at the same
/// moment run one after the other and the second one settles. Settlement is
/// idempotent: a repeated confirmation, a retried request or a second run of
/// <see cref="SettleAsync"/> finds the journal and posts nothing, and the
/// unique index on <c>credit_journals.session_id</c> refuses a second journal
/// even if a caller skipped the locks.
/// </summary>
public sealed class SettlementService(CircleShiftDbContext db, IClock clock, ILogger<SettlementService> logger)
{
    /// <summary>
    /// Records that <paramref name="memberId"/> confirms the session took
    /// place. The second participant's confirmation completes and settles it.
    /// Confirming again changes nothing and reports <see cref="CompletionOutcome.Replayed"/>.
    /// </summary>
    public async Task<CompletionOutcome> ConfirmCompletionAsync(
        Guid memberId,
        Guid sessionId,
        int expectedRevision,
        CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        var strategy = db.Database.CreateExecutionStrategy();
        var outcome = await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(cancellationToken)
                : null;

            var session = await LockSessionAsync(sessionId, memberId, cancellationToken)
                ?? throw new DomainException("session.not_found", "No session with this id.");

            var confirmation = session.ConfirmCompletion(memberId, expectedRevision, now);
            var settled = await SettleLoadedAsync(session, memberId, now, cancellationToken);
            if (confirmation is null && !settled)
            {
                return CompletionOutcome.Replayed;
            }

            try
            {
                await db.SaveChangesAsync(cancellationToken);
                if (transaction is not null)
                {
                    await transaction.CommitAsync(cancellationToken);
                }
            }
            catch (DbUpdateConcurrencyException)
            {
                throw new DomainException("session.stale_revision", "This session changed since you loaded it. Reload and try again.");
            }
            catch (DbUpdateException error) when (IsDuplicateConfirmationOrJournal(error))
            {
                // Someone else's write got there first without our locks; theirs stands.
                return CompletionOutcome.Replayed;
            }

            return settled ? CompletionOutcome.Settled : CompletionOutcome.Confirmed;
        });

        db.ChangeTracker.Clear();
        logger.LogInformation("Member {MemberId} confirmed session {SessionId}: {Outcome}", memberId, sessionId, outcome);
        return outcome;
    }

    /// <summary>
    /// Settles a completed session that has no journal yet, for retries and
    /// recovery jobs. Returns true when this call posted the journal, false
    /// when the session is not completed or was already settled; running it
    /// any number of times, at once or one after another, posts one journal.
    /// </summary>
    public async Task<bool> SettleAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        var strategy = db.Database.CreateExecutionStrategy();
        var posted = await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(cancellationToken)
                : null;

            var session = await LockSessionAsync(sessionId, null, cancellationToken);
            if (session is null)
            {
                return false;
            }

            // The member whose confirmation completed the session closes the exchange.
            var lastConfirmation = session.Confirmations.OrderBy(confirmation => confirmation.ConfirmedAt).LastOrDefault();
            if (lastConfirmation is null || !await SettleLoadedAsync(session, lastConfirmation.MemberId, now, cancellationToken))
            {
                return false;
            }

            try
            {
                await db.SaveChangesAsync(cancellationToken);
                if (transaction is not null)
                {
                    await transaction.CommitAsync(cancellationToken);
                }
            }
            catch (DbUpdateException error) when (IsDuplicateConfirmationOrJournal(error))
            {
                return false;
            }

            return true;
        });

        db.ChangeTracker.Clear();
        if (posted)
        {
            logger.LogInformation("Settled session {SessionId}", sessionId);
        }

        return posted;
    }

    /// <summary>Settles every completed session that is missing its journal; returns how many were posted.</summary>
    public async Task<int> SettleOutstandingAsync(CancellationToken cancellationToken = default)
    {
        var outstanding = await db.Sessions.AsNoTracking()
            .Where(session => session.Status == SessionStatus.Completed && !db.CreditJournals.Any(journal => journal.SessionId == session.Id))
            .OrderBy(session => session.CompletedAt)
            .Select(session => session.Id)
            .ToListAsync(cancellationToken);
        var posted = 0;
        foreach (var sessionId in outstanding)
        {
            if (await SettleAsync(sessionId, cancellationToken))
            {
                posted++;
            }
        }

        return posted;
    }

    /// <summary>
    /// Locks both participants, then the session row, and loads the session
    /// tracked with its confirmations. With <paramref name="participantId"/>,
    /// only a session of that member is found.
    /// </summary>
    private async Task<ExchangeSession?> LockSessionAsync(Guid sessionId, Guid? participantId, CancellationToken cancellationToken)
    {
        var members = await db.Sessions.AsNoTracking()
            .Where(session => session.Id == sessionId
                && (participantId == null || session.ProviderId == participantId || session.LearnerId == participantId))
            .Select(session => new { session.ProviderId, session.LearnerId })
            .SingleOrDefaultAsync(cancellationToken);
        if (members is null)
        {
            return null;
        }

        // Same order as booking (members first), so the two never wait on each other in a cycle.
        await LedgerQueries.LockMembersAsync(db, members.ProviderId, members.LearnerId, cancellationToken);
        if (db.Database.IsRelational())
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM exchange_sessions WHERE id = {sessionId} FOR UPDATE",
                cancellationToken);
        }

        return await db.Sessions
            .Include(session => session.Confirmations)
            .SingleAsync(session => session.Id == sessionId, cancellationToken);
    }

    /// <summary>
    /// Adds the settlement journal and the exchange's completed step when the
    /// loaded session is completed and has no journal yet. Saves nothing.
    /// </summary>
    private async Task<bool> SettleLoadedAsync(ExchangeSession session, Guid actorId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (session.Status != SessionStatus.Completed
            || await db.CreditJournals.AnyAsync(journal => journal.SessionId == session.Id, cancellationToken))
        {
            return false;
        }

        var exchange = await db.Exchanges.SingleAsync(candidate => candidate.Id == session.ExchangeId, cancellationToken);
        var (journal, completed) = session.Settle(Guid.NewGuid(), exchange, actorId, now);
        db.CreditJournals.Add(journal);
        if (completed is not null)
        {
            db.ExchangeEvents.Add(completed);
        }

        return true;
    }

    private static bool IsDuplicateConfirmationOrJournal(DbUpdateException error) =>
        error.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation } unique
        && unique.ConstraintName is "ux_credit_journals_session" or "ux_completion_confirmations_session_member" or "ux_exchange_events_exchange_version";
}

/// <summary>What a confirmation did.</summary>
public enum CompletionOutcome
{
    /// <summary>The caller's confirmation was recorded; the other member has not confirmed yet.</summary>
    Confirmed,

    /// <summary>The caller's confirmation completed the session and its credits were settled.</summary>
    Settled,

    /// <summary>The caller had already confirmed; nothing changed.</summary>
    Replayed,
}
