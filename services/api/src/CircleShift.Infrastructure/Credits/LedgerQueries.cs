using CircleShift.Domain.Sessions;
using CircleShift.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CircleShift.Infrastructure.Credits;

/// <summary>
/// Reads shared by booking, settlement and the wallet. A balance is the sum of
/// the member's ledger entries; held minutes are what the member will spend
/// as the learner of sessions that are booked but not settled yet.
/// </summary>
internal static class LedgerQueries
{
    public static async Task<int> BalanceAsync(CircleShiftDbContext db, Guid memberId, CancellationToken cancellationToken) =>
        await db.CreditEntries.AsNoTracking()
            .Where(entry => entry.MemberId == memberId)
            .SumAsync(entry => (int?)entry.DeltaMinutes, cancellationToken) ?? 0;

    public static async Task<int> HeldAsync(CircleShiftDbContext db, Guid memberId, CancellationToken cancellationToken) =>
        await db.Sessions.AsNoTracking()
            .Where(session => session.LearnerId == memberId
                && (session.Status == SessionStatus.Scheduled
                    || (session.Status == SessionStatus.Completed && !db.CreditJournals.Any(journal => journal.SessionId == session.Id))))
            .SumAsync(session => (int?)session.Minutes, cancellationToken) ?? 0;

    /// <summary>
    /// Locks two members' rows in a fixed order, so bookings and settlements
    /// touching the same member run one after the other (no-op without a
    /// relational database).
    /// </summary>
    public static async Task LockMembersAsync(CircleShiftDbContext db, Guid one, Guid other, CancellationToken cancellationToken)
    {
        if (!db.Database.IsRelational())
        {
            return;
        }

        var first = one.CompareTo(other) < 0 ? one : other;
        var second = first == one ? other : one;
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM members WHERE id IN ({first}, {second}) ORDER BY id FOR UPDATE",
            cancellationToken);
    }
}
