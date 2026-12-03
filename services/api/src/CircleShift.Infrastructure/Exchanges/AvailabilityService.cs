using CircleShift.Domain;
using CircleShift.Domain.Availability;
using CircleShift.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CircleShift.Infrastructure.Exchanges;

/// <summary>
/// A member's weekly availability. Only the member reads or writes it; other
/// members only ever see slots suggested from the overlap of two weeks, never
/// the windows themselves.
/// </summary>
public sealed class AvailabilityService(CircleShiftDbContext db)
{
    /// <summary>The member's week; with no windows yet, the zone defaults to their profile zone.</summary>
    public async Task<WeeklyAvailability> GetOwnAsync(Guid memberId, CancellationToken cancellationToken = default)
    {
        var windows = await LoadAsync(memberId, cancellationToken);
        var zone = windows.Count > 0
            ? windows[0].TimeZoneId
            : await db.Members.AsNoTracking()
                .Where(member => member.Id == memberId)
                .Select(member => member.TimeZoneId)
                .SingleOrDefaultAsync(cancellationToken)
              ?? throw new DomainException("member.not_found", "No member with this id.");

        return new WeeklyAvailability(zone, [.. windows.Select(window => window.Times)]);
    }

    /// <summary>Replaces the whole week in one transaction.</summary>
    public async Task<WeeklyAvailability> ReplaceOwnAsync(
        Guid memberId,
        string? timeZoneId,
        IReadOnlyList<WindowTimes> windows,
        CancellationToken cancellationToken = default)
    {
        var replacement = AvailabilityWindow.WeeklySet(memberId, timeZoneId, windows);
        if (!await db.Members.AnyAsync(member => member.Id == memberId, cancellationToken))
        {
            throw new DomainException("member.not_found", "No member with this id.");
        }

        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(cancellationToken)
                : null;
            if (transaction is not null)
            {
                // Two saves of the same week run one after the other instead of colliding on the unique index.
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM members WHERE id = {memberId} FOR UPDATE",
                    cancellationToken);
            }

            db.AvailabilityWindows.RemoveRange(
                await db.AvailabilityWindows.Where(window => window.MemberId == memberId).ToListAsync(cancellationToken));
            // Delete before insert, so the unique (member, day, start) index never sees both weeks.
            await db.SaveChangesAsync(cancellationToken);
            db.AvailabilityWindows.AddRange(replacement);
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }
        });

        db.ChangeTracker.Clear();
        return await GetOwnAsync(memberId, cancellationToken);
    }

    /// <summary>The member's windows, Monday first.</summary>
    internal async Task<List<AvailabilityWindow>> LoadAsync(Guid memberId, CancellationToken cancellationToken)
    {
        var windows = await db.AvailabilityWindows.AsNoTracking()
            .Where(window => window.MemberId == memberId)
            .ToListAsync(cancellationToken);
        return [.. windows
            .OrderBy(window => AvailabilityWindow.MondayFirst(window.Day))
            .ThenBy(window => window.StartMinute)];
    }
}

public sealed record WeeklyAvailability(string TimeZoneId, IReadOnlyList<WindowTimes> Windows);
