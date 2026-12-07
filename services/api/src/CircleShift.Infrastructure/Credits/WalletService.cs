using CircleShift.Application.Abstractions;
using CircleShift.Domain;
using CircleShift.Domain.Credits;
using CircleShift.Domain.Sessions;
using CircleShift.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CircleShift.Infrastructure.Credits;

/// <summary>
/// A member's own wallet: balance, minutes held by booked sessions, sessions
/// waiting for confirmations, the append-only entry history and the one-time,
/// labelled bootstrap grant. Members only ever read their own wallet.
/// </summary>
public sealed class WalletService(CircleShiftDbContext db, IClock clock, ILogger<WalletService> logger)
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 50;

    public async Task<WalletView> GetAsync(Guid memberId, CancellationToken cancellationToken = default)
    {
        var balance = await LedgerQueries.BalanceAsync(db, memberId, cancellationToken);
        var held = await LedgerQueries.HeldAsync(db, memberId, cancellationToken);
        var totals = await db.CreditEntries.AsNoTracking()
            .Where(entry => entry.MemberId == memberId)
            .GroupBy(entry => entry.PostingType)
            .Select(group => new { Type = group.Key, Minutes = group.Sum(entry => entry.DeltaMinutes) })
            .ToListAsync(cancellationToken);
        int Total(PostingType type) => Math.Abs(totals.FirstOrDefault(total => total.Type == type)?.Minutes ?? 0);

        var bootstrap = await db.CreditJournals.AsNoTracking()
            .Where(journal => journal.GranteeId == memberId)
            .Select(journal => new { journal.Id, journal.PostedAt })
            .SingleOrDefaultAsync(cancellationToken);

        // Booked sessions that have ended but still wait for one or both confirmations: credits move once both confirm.
        var now = clock.UtcNow;
        var waiting = await db.Sessions.AsNoTracking()
            .Include(session => session.Confirmations)
            .Where(session => (session.ProviderId == memberId || session.LearnerId == memberId)
                && session.Status == SessionStatus.Scheduled
                && session.EndAt <= now)
            .OrderBy(session => session.EndAt)
            .ToListAsync(cancellationToken);

        return new WalletView(
            balance,
            held,
            Wallet.Available(balance, held),
            Total(PostingType.Earn),
            Total(PostingType.Spend),
            bootstrap is null ? null : new BootstrapGrantView(bootstrap.Id, Total(PostingType.Grant), bootstrap.PostedAt),
            [.. waiting.Select(session => new PendingSettlementView(
                session.Id,
                session.ExchangeId,
                session.Minutes,
                session.LearnerId == memberId ? -session.Minutes : session.Minutes,
                session.EndAt,
                session.HasConfirmed(memberId),
                session.HasConfirmed(session.ProviderId == memberId ? session.LearnerId : session.ProviderId)))]);
    }

    /// <summary>The caller's entries, newest first, each with the balance right after it.</summary>
    public async Task<WalletEntryPage> ListEntriesAsync(Guid memberId, int? limit, int? offset, CancellationToken cancellationToken = default)
    {
        var take = limit ?? DefaultPageSize;
        var skip = offset ?? 0;
        if (take is < 1 or > MaxPageSize || skip < 0)
        {
            throw new DomainException("wallet.paging_invalid", $"Use a limit of 1-{MaxPageSize} and an offset of 0 or more.");
        }

        var ordered =
            from entry in db.CreditEntries.AsNoTracking()
            join journal in db.CreditJournals.AsNoTracking() on entry.JournalId equals journal.Id
            where entry.MemberId == memberId
            orderby journal.PostedAt descending, entry.Id descending
            select new
            {
                entry.Id,
                entry.JournalId,
                entry.PostingType,
                entry.DeltaMinutes,
                journal.Kind,
                journal.SessionId,
                journal.Memo,
                journal.PostedAt,
            };

        var total = await ordered.CountAsync(cancellationToken);
        var balance = await LedgerQueries.BalanceAsync(db, memberId, cancellationToken);
        var newer = skip == 0 ? 0 : await ordered.Take(skip).SumAsync(entry => entry.DeltaMinutes, cancellationToken);
        var page = await ordered.Skip(skip).Take(take).ToListAsync(cancellationToken);

        // Name the other member of each settled session (they were both in it, so this reveals nothing new).
        var sessionIds = page.Where(entry => entry.SessionId != null).Select(entry => entry.SessionId!.Value).Distinct().ToList();
        var sessions = await db.Sessions.AsNoTracking()
            .Where(session => sessionIds.Contains(session.Id))
            .Select(session => new { session.Id, session.ExchangeId, session.ProviderId, session.LearnerId })
            .ToListAsync(cancellationToken);
        var otherIds = sessions.Select(session => session.ProviderId == memberId ? session.LearnerId : session.ProviderId).Distinct().ToList();
        var names = await db.Members.AsNoTracking()
            .Where(member => otherIds.Contains(member.Id))
            .Select(member => new { member.Id, member.DisplayName })
            .ToDictionaryAsync(member => member.Id, member => member.DisplayName, cancellationToken);

        var running = balance - newer;
        var items = new List<WalletEntryView>(page.Count);
        foreach (var entry in page)
        {
            var session = entry.SessionId is { } id ? sessions.Single(candidate => candidate.Id == id) : null;
            var otherId = session is null ? (Guid?)null : session.ProviderId == memberId ? session.LearnerId : session.ProviderId;
            items.Add(new WalletEntryView(
                entry.Id,
                entry.JournalId,
                entry.Kind,
                entry.PostingType,
                entry.DeltaMinutes,
                running,
                entry.Memo,
                entry.PostedAt,
                entry.SessionId,
                session?.ExchangeId,
                otherId is { } other ? new WalletCounterpart(other, names.GetValueOrDefault(other, "A former member")) : null));
            running -= entry.DeltaMinutes;
        }

        return new WalletEntryPage(items, total, take, skip);
    }

    /// <summary>
    /// Issues the member's labelled starting credits from the community pool,
    /// once. Returns true when this call posted the grant; a member who
    /// already has it gets false and nothing changes.
    /// </summary>
    public async Task<bool> ClaimBootstrapAsync(Guid memberId, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        var strategy = db.Database.CreateExecutionStrategy();
        var posted = await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(cancellationToken)
                : null;
            await LedgerQueries.LockMembersAsync(db, memberId, memberId, cancellationToken);

            if (await db.CreditJournals.AnyAsync(journal => journal.GranteeId == memberId, cancellationToken))
            {
                return false;
            }

            db.CreditJournals.Add(CreditJournal.BootstrapGrant(Guid.NewGuid(), memberId, Wallet.BootstrapMinutes, now));
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                if (transaction is not null)
                {
                    await transaction.CommitAsync(cancellationToken);
                }
            }
            catch (DbUpdateException error) when (error.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
            {
                return false;
            }

            return true;
        });

        db.ChangeTracker.Clear();
        if (posted)
        {
            logger.LogInformation("Member {MemberId} claimed bootstrap credits", memberId);
        }

        return posted;
    }
}

public sealed record BootstrapGrantView(Guid JournalId, int Minutes, DateTimeOffset PostedAt);

/// <summary>A booked session that has ended and waits for confirmations; <see cref="DeltaMinutes"/> is what settling it will do to this wallet.</summary>
public sealed record PendingSettlementView(
    Guid SessionId,
    Guid ExchangeId,
    int Minutes,
    int DeltaMinutes,
    DateTimeOffset EndAt,
    bool ConfirmedByMe,
    bool ConfirmedByOther);

public sealed record WalletView(
    int Balance,
    int Held,
    int Available,
    int Earned,
    int Spent,
    BootstrapGrantView? Bootstrap,
    IReadOnlyList<PendingSettlementView> AwaitingConfirmation);

public sealed record WalletCounterpart(Guid Id, string DisplayName);

public sealed record WalletEntryView(
    Guid Id,
    Guid JournalId,
    CreditJournalKind Kind,
    PostingType PostingType,
    int DeltaMinutes,
    int BalanceAfter,
    string Memo,
    DateTimeOffset PostedAt,
    Guid? SessionId,
    Guid? ExchangeId,
    WalletCounterpart? Counterpart);

public sealed record WalletEntryPage(IReadOnlyList<WalletEntryView> Items, int Total, int Limit, int Offset);
