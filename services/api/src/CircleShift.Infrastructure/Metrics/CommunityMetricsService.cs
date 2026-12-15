using CircleShift.Application.Abstractions;
using CircleShift.Domain.Circles;
using CircleShift.Domain.Metrics;
using CircleShift.Domain.Sessions;
using CircleShift.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CircleShift.Infrastructure.Metrics;

/// <summary>
/// Reads the facts behind <see cref="CommunityMetrics"/>: timestamps, minutes,
/// seat counts and member ids only. No names, texts or post content are loaded,
/// and the member ids never leave <see cref="CommunityMetrics.Compute"/>.
/// Activity is read from the start of history so "new member" and retention
/// cohorts use each member's real first week, not the first week shown.
/// </summary>
public sealed class CommunityMetricsService(CircleShiftDbContext db, IClock clock)
{
    public async Task<CommunityReport> ReportAsync(int weeks, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        var firstWeek = CommunityMetrics.WeekStart(now).AddDays(-7 * (Math.Clamp(weeks, CommunityMetrics.MinWeeks, CommunityMetrics.MaxWeeks) - 1));

        var invitations = await db.Exchanges.AsNoTracking()
            .Select(exchange => new { exchange.RequesterId, exchange.RecipientId, exchange.CreatedAt, exchange.RespondedAt })
            .ToListAsync(cancellationToken);
        var sessions = await db.Sessions.AsNoTracking()
            .Where(session => session.Status == SessionStatus.Completed && session.CompletedAt != null)
            .Select(session => new { session.ProviderId, session.LearnerId, CompletedAt = session.CompletedAt!.Value, session.Minutes })
            .ToListAsync(cancellationToken);
        var reservations = await db.EventReservations.AsNoTracking()
            .Where(reservation => reservation.CancelledAt == null)
            .Select(reservation => new { reservation.MemberId, reservation.ReservedAt })
            .ToListAsync(cancellationToken);
        var events = await db.CircleEvents.AsNoTracking()
            .Where(item => item.StartAt >= firstWeek)
            .Select(item => new EventFact(item.StartAt, item.Capacity, item.ReservedCount, item.Status == CircleEventStatus.Cancelled))
            .ToListAsync(cancellationToken);

        var activity = new List<MemberActivity>();
        foreach (var invitation in invitations)
        {
            activity.Add(new MemberActivity(invitation.RequesterId, invitation.CreatedAt));
            if (invitation.RespondedAt is { } responded)
            {
                activity.Add(new MemberActivity(invitation.RecipientId, responded));
            }
        }

        foreach (var session in sessions)
        {
            activity.Add(new MemberActivity(session.ProviderId, session.CompletedAt));
            activity.Add(new MemberActivity(session.LearnerId, session.CompletedAt));
        }

        activity.AddRange(reservations.Select(reservation => new MemberActivity(reservation.MemberId, reservation.ReservedAt)));

        var inputs = new CommunityInputs(
            activity,
            [.. invitations.Select(invitation => invitation.CreatedAt)],
            [.. sessions.Select(session => new CompletedSessionFact(session.CompletedAt, session.Minutes))],
            [.. reservations.Select(reservation => reservation.ReservedAt)],
            events);
        return CommunityMetrics.Compute(inputs, weeks, now);
    }
}
