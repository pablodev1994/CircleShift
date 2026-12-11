using CircleShift.Application.Abstractions;
using CircleShift.Domain.Messaging;
using CircleShift.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CircleShift.Infrastructure.Messaging;

/// <summary>
/// Delivers real-time notices that the sending request could not (transport
/// down, process stopped between commit and notice). A round claims due
/// pending entries with <c>FOR UPDATE SKIP LOCKED</c> and a lease, so several
/// API instances never work on the same notice at once, then announces each
/// stored message through <see cref="IMessageNotifier"/>. Delivery is at least
/// once: a notice may repeat, and clients dedupe by message id.
/// </summary>
public sealed class MessageOutboxRelay(
    CircleShiftDbContext db,
    IMessageNotifier notifier,
    MessagingOptions options,
    IClock clock,
    ILogger<MessageOutboxRelay> logger)
{
    public async Task<OutboxRunResult> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        var entries = await ClaimAsync(cancellationToken);
        if (entries.Count == 0)
        {
            return OutboxRunResult.Empty;
        }

        var messageIds = entries.Select(entry => entry.MessageId).ToList();
        var conversationIds = entries.Select(entry => entry.ConversationId).Distinct().ToList();
        var messages = await db.Messages.AsNoTracking()
            .Where(message => messageIds.Contains(message.Id))
            .ToDictionaryAsync(message => message.Id, cancellationToken);
        var members = (await db.ConversationMembers.AsNoTracking()
                .Where(member => conversationIds.Contains(member.ConversationId))
                .Select(member => new { member.ConversationId, member.MemberId })
                .ToListAsync(cancellationToken))
            .GroupBy(member => member.ConversationId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<Guid>)[.. group.Select(member => member.MemberId).Order()]);

        int delivered = 0, retried = 0, abandoned = 0;
        foreach (var entry in entries.OrderBy(entry => entry.ConversationId).ThenBy(entry => messages[entry.MessageId].Sequence))
        {
            var message = messages[entry.MessageId];
            try
            {
                await notifier.MessageStoredAsync(
                    ConversationService.NoticeFor(MessageView.From(message), members.GetValueOrDefault(message.ConversationId, [])),
                    cancellationToken);
                entry.MarkDelivered(clock.UtcNow);
                delivered++;
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                entry.MarkFailed(error.GetType().Name, clock.UtcNow, options.OutboxMaxAttempts, MessageOutboxEntry.Backoff(entry.Attempts));
                if (entry.Status == MessageOutboxStatus.Abandoned)
                {
                    abandoned++;
                }
                else
                {
                    retried++;
                }
            }
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // The sending request finished some of these notices meanwhile; its result stands.
            db.ChangeTracker.Clear();
        }

        var result = new OutboxRunResult(entries.Count, delivered, retried, abandoned);
        logger.LogInformation(
            "Message outbox round: {Claimed} claimed, {Delivered} delivered, {Retried} to retry, {Abandoned} given up",
            result.Claimed,
            result.Delivered,
            result.Retried,
            result.Abandoned);
        return result;
    }

    /// <summary>Runs rounds until one finds fewer due notices than a full batch (or <paramref name="maxRounds"/>).</summary>
    public async Task<OutboxRunResult> DrainAsync(int maxRounds = 100, CancellationToken cancellationToken = default)
    {
        var total = OutboxRunResult.Empty;
        for (var round = 0; round < maxRounds; round++)
        {
            var result = await RunOnceAsync(cancellationToken);
            total += result;
            if (result.Claimed < options.OutboxBatchSize)
            {
                break;
            }
        }

        return total;
    }

    private async Task<List<MessageOutboxEntry>> ClaimAsync(CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        var now = clock.UtcNow;
        var leaseUntil = now.AddSeconds(options.OutboxLeaseSeconds);
        if (!db.Database.IsRelational())
        {
            var due = await db.MessageOutbox
                .Where(entry => entry.Status == MessageOutboxStatus.Pending && entry.NextAttemptAt <= now)
                .OrderBy(entry => entry.NextAttemptAt)
                .ThenBy(entry => entry.MessageId)
                .Take(options.OutboxBatchSize)
                .ToListAsync(cancellationToken);
            due.ForEach(entry => entry.Claim(leaseUntil));
            await db.SaveChangesAsync(cancellationToken);
            return due;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var claimed = await db.MessageOutbox
            .FromSql($"""
                SELECT * FROM message_outbox
                WHERE status = 'pending' AND next_attempt_at <= {now}
                ORDER BY next_attempt_at, message_id
                LIMIT {options.OutboxBatchSize}
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(cancellationToken);
        claimed.ForEach(entry => entry.Claim(leaseUntil));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return claimed;
    }
}

public sealed record OutboxRunResult(int Claimed, int Delivered, int Retried, int Abandoned)
{
    public static OutboxRunResult Empty { get; } = new(0, 0, 0, 0);

    public static OutboxRunResult operator +(OutboxRunResult left, OutboxRunResult right) =>
        new(left.Claimed + right.Claimed, left.Delivered + right.Delivered, left.Retried + right.Retried, left.Abandoned + right.Abandoned);
}
