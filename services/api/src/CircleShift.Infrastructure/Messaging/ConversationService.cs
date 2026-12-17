using System.Diagnostics;
using CircleShift.Application.Abstractions;
using CircleShift.Domain;
using CircleShift.Domain.Exchanges;
using CircleShift.Domain.Messaging;
using CircleShift.Infrastructure.Observability;
using CircleShift.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CircleShift.Infrastructure.Messaging;

/// <summary>
/// Private conversations between the two members of an agreed exchange. Only
/// conversation members can see or write; for everyone else a conversation
/// does not exist (404). Every message is stored first (in one transaction
/// that takes the next sequence number under a row lock) and only then
/// announced through <see cref="IMessageNotifier"/>.
/// </summary>
public sealed class ConversationService(
    CircleShiftDbContext db,
    IMessageNotifier notifier,
    MessagingOptions options,
    IClock clock,
    ILogger<ConversationService> logger)
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 50;
    public const int DefaultHistoryPageSize = 50;
    public const int MaxHistoryPageSize = 100;

    private const int MaxSendAttempts = 5;

    /// <summary>
    /// The EF in-memory provider (tests) has no transactions or row locks and
    /// can half-apply a failed save, so sends there run one at a time instead.
    /// </summary>
    private static readonly SemaphoreSlim NonRelationalSendLock = new(1, 1);

    /// <summary>Opens the conversation of an exchange the caller takes part in, or returns the existing one.</summary>
    public async Task<(ConversationView Conversation, bool Created)> OpenForExchangeAsync(
        Guid memberId,
        Guid exchangeId,
        CancellationToken cancellationToken = default)
    {
        var exchange = await db.Exchanges.AsNoTracking()
            .SingleOrDefaultAsync(
                candidate => candidate.Id == exchangeId && (candidate.RequesterId == memberId || candidate.RecipientId == memberId),
                cancellationToken)
            ?? throw new DomainException("conversation.exchange_not_found", "No exchange with this id.");

        var existingId = await ConversationIdOfAsync(exchangeId, cancellationToken);
        if (existingId is { } id)
        {
            return (await RequireViewAsync(memberId, id, cancellationToken), false);
        }

        var (conversation, members) = Conversation.Open(Guid.NewGuid(), exchange, clock.UtcNow);
        if (await BlockedAsync(exchange.RequesterId, exchange.RecipientId, cancellationToken))
        {
            throw BlockRefusal(CircleShiftTelemetry.Surfaces.ConversationOpen, exchange.Id);
        }

        db.Conversations.Add(conversation);
        db.ConversationMembers.AddRange(members);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (IsUniqueViolation(error))
        {
            // A parallel request opened it first (ux_conversations_exchange_id).
            db.ChangeTracker.Clear();
            var winner = await ConversationIdOfAsync(exchangeId, cancellationToken)
                ?? throw new InvalidOperationException("The conversation that won the race is missing.");
            return (await RequireViewAsync(memberId, winner, cancellationToken), false);
        }

        logger.LogInformation("Member {MemberId} opened conversation {ConversationId} for exchange {ExchangeId}", memberId, conversation.Id, exchangeId);
        return (await RequireViewAsync(memberId, conversation.Id, cancellationToken), true);
    }

    public Task<bool> IsMemberAsync(Guid memberId, Guid conversationId, CancellationToken cancellationToken = default) =>
        db.ConversationMembers.AnyAsync(member => member.ConversationId == conversationId && member.MemberId == memberId, cancellationToken);

    public async Task<ConversationView?> FindAsync(Guid memberId, Guid conversationId, CancellationToken cancellationToken = default) =>
        (await ToViewsAsync(memberId, Mine(memberId).Where(conversation => conversation.Id == conversationId), cancellationToken)).SingleOrDefault();

    /// <summary>The caller's conversations, most recent activity first.</summary>
    public async Task<ConversationPage> ListAsync(Guid memberId, int? limit, int? offset, CancellationToken cancellationToken = default)
    {
        var take = limit ?? DefaultPageSize;
        var skip = offset ?? 0;
        if (take is < 1 or > MaxPageSize || skip < 0)
        {
            throw new DomainException("conversations.paging_invalid", $"Use a limit of 1-{MaxPageSize} and an offset of 0 or more.");
        }

        var conversations = Mine(memberId);
        var total = await conversations.CountAsync(cancellationToken);
        var items = await ToViewsAsync(
            memberId,
            conversations
                .OrderByDescending(conversation => conversation.LastMessageAt ?? conversation.CreatedAt)
                .ThenByDescending(conversation => conversation.Id)
                .Skip(skip)
                .Take(take),
            cancellationToken);
        return new ConversationPage(items, total, take, skip);
    }

    /// <summary>
    /// Stores a message, then announces it. A retry with the same delivery id
    /// returns the stored message (and announces it again, since the first
    /// notice may have been lost); the same id with other text is refused.
    /// </summary>
    public async Task<SendResult> SendAsync(
        Guid senderId,
        Guid conversationId,
        Guid clientMessageId,
        string? body,
        CancellationToken cancellationToken = default)
    {
        // One span per send; its tags are ids and outcomes, never the message text.
        using var activity = CircleShiftTelemetry.Activities.StartActivity("conversation.send");
        activity?.SetTag("circleshift.conversation_id", conversationId);
        try
        {
            var result = await SendCoreAsync(senderId, conversationId, clientMessageId, body, cancellationToken);
            activity?.SetTag("circleshift.message.sequence", result.Message.Sequence);
            activity?.SetTag("circleshift.message.replayed", result.Replayed);
            if (!result.Replayed)
            {
                CircleShiftTelemetry.MessagesStored.Add(1);
            }

            return result;
        }
        catch (DomainException refused)
        {
            activity?.SetStatus(ActivityStatusCode.Error, refused.Code);
            CircleShiftTelemetry.MessagesRefused.Add(1, new KeyValuePair<string, object?>("code", refused.Code));
            throw;
        }
    }

    private async Task<SendResult> SendCoreAsync(
        Guid senderId,
        Guid conversationId,
        Guid clientMessageId,
        string? body,
        CancellationToken cancellationToken)
    {
        if (clientMessageId == Guid.Empty)
        {
            throw new DomainException("message.delivery_id_required", "Send a delivery id (a new UUID per message).");
        }

        SendResult? result = null;
        for (var attempt = 1; result is null; attempt++)
        {
            var serialize = !db.Database.IsRelational();
            if (serialize)
            {
                await NonRelationalSendLock.WaitAsync(cancellationToken);
            }

            try
            {
                result = await TrySendAsync(senderId, conversationId, clientMessageId, body, cancellationToken);
            }
            catch (DbUpdateException error) when (IsUniqueViolation(error) || error is DbUpdateConcurrencyException)
            {
                // Another request took the delivery id or the sequence number first: look again.
                db.ChangeTracker.Clear();
                if (attempt >= MaxSendAttempts)
                {
                    throw new DomainException("message.busy", "The conversation is busy. Send the message again.");
                }
            }
            finally
            {
                if (serialize)
                {
                    NonRelationalSendLock.Release();
                }
            }
        }

        if (result.Replayed)
        {
            // The first notice may have been lost with the first response: announce again.
            await NotifyAsync(result, cancellationToken);
        }
        else
        {
            await DeliverAsync(result, cancellationToken);
        }

        return result;
    }

    /// <summary>
    /// A page of a conversation's messages, oldest first. With <paramref name="after"/>
    /// (a sequence number) it returns the messages that follow it — how a client
    /// catches up after a reconnect; otherwise the newest messages before
    /// <paramref name="before"/> (or the newest of all) — how it scrolls back.
    /// </summary>
    public async Task<MessagePage> HistoryAsync(
        Guid memberId,
        Guid conversationId,
        long? after,
        long? before,
        int? limit,
        CancellationToken cancellationToken = default)
    {
        var take = limit ?? DefaultHistoryPageSize;
        if (take is < 1 or > MaxHistoryPageSize)
        {
            throw new DomainException("messages.paging_invalid", $"Use a limit of 1-{MaxHistoryPageSize}.");
        }

        if (after is not null && before is not null)
        {
            throw new DomainException("messages.cursor_invalid", "Use either after or before, not both.");
        }

        if (after < 0 || before < 1)
        {
            throw new DomainException("messages.cursor_invalid", "after must be 0 or more and before 1 or more.");
        }

        var lastSequence = await db.Conversations.AsNoTracking()
            .Where(conversation => conversation.Id == conversationId
                && db.ConversationMembers.Any(member => member.ConversationId == conversation.Id && member.MemberId == memberId))
            .Select(conversation => (long?)conversation.LastSequence)
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw NotFound();

        var messages = db.Messages.AsNoTracking().Where(message => message.ConversationId == conversationId);
        if (after is { } from)
        {
            var newer = await messages
                .Where(message => message.Sequence > from)
                .OrderBy(message => message.Sequence)
                .Take(take + 1)
                .ToListAsync(cancellationToken);
            return new MessagePage([.. newer.Take(take).Select(MessageView.From)], newer.Count > take, lastSequence);
        }

        var until = before ?? long.MaxValue;
        var older = await messages
            .Where(message => message.Sequence < until)
            .OrderByDescending(message => message.Sequence)
            .Take(take + 1)
            .ToListAsync(cancellationToken);
        return new MessagePage(
            [.. older.Take(take).OrderBy(message => message.Sequence).Select(MessageView.From)],
            older.Count > take,
            lastSequence);
    }

    /// <summary>
    /// Moves the caller's read position forward to <paramref name="sequence"/>
    /// (capped at the newest message). It never moves back, also when two
    /// devices report their positions at the same time.
    /// </summary>
    public async Task<ConversationView> MarkReadAsync(Guid memberId, Guid conversationId, long sequence, CancellationToken cancellationToken = default)
    {
        if (sequence < 0)
        {
            throw new DomainException("conversation.read_position_invalid", "The read position is a sequence number of 0 or more.");
        }

        var lastSequence = await db.Conversations.AsNoTracking()
            .Where(conversation => conversation.Id == conversationId)
            .Select(conversation => (long?)conversation.LastSequence)
            .SingleOrDefaultAsync(cancellationToken);
        var seat = lastSequence is null
            ? null
            : await db.ConversationMembers.SingleOrDefaultAsync(
                member => member.ConversationId == conversationId && member.MemberId == memberId,
                cancellationToken);
        if (seat is null)
        {
            throw NotFound();
        }

        var position = Math.Min(sequence, lastSequence!.Value);
        if (db.Database.IsRelational())
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE conversation_members SET last_read_sequence = GREATEST(last_read_sequence, {position}) WHERE conversation_id = {conversationId} AND member_id = {memberId}",
                cancellationToken);
        }
        else
        {
            seat.MarkRead(position);
            await db.SaveChangesAsync(cancellationToken);
        }

        db.ChangeTracker.Clear();
        return await RequireViewAsync(memberId, conversationId, cancellationToken);
    }

    /// <summary>The notice announcing a stored message to the conversation's members.</summary>
    public static StoredMessageNotice NoticeFor(MessageView message, IReadOnlyList<Guid> memberIds) =>
        new(
            message.ConversationId,
            message.Id,
            message.Sequence,
            message.SenderId,
            message.ClientMessageId,
            message.Body,
            message.CreatedAt,
            memberIds);

    private async Task<SendResult> TrySendAsync(
        Guid senderId,
        Guid conversationId,
        Guid clientMessageId,
        string? body,
        CancellationToken cancellationToken)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(cancellationToken)
                : null;

            var seat = await db.ConversationMembers
                .SingleOrDefaultAsync(member => member.ConversationId == conversationId && member.MemberId == senderId, cancellationToken)
                ?? throw NotFound();

            if (await StoredAsync(senderId, conversationId, clientMessageId, cancellationToken) is { } stored)
            {
                return await ReplayAsync(stored, body, cancellationToken);
            }

            // Serializes senders of this conversation, so sequence numbers stay gap-free.
            if (db.Database.IsRelational())
            {
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM conversations WHERE id = {conversationId} FOR UPDATE",
                    cancellationToken);
            }

            var conversation = await db.Conversations.SingleAsync(candidate => candidate.Id == conversationId, cancellationToken);
            var status = await db.Exchanges.AsNoTracking()
                .Where(exchange => exchange.Id == conversation.ExchangeId)
                .Select(exchange => exchange.Status)
                .SingleAsync(cancellationToken);
            if (!Conversation.AcceptsMessages(status))
            {
                throw new DomainException(
                    "conversation.closed",
                    $"This exchange is {status.ToName()}, so the conversation is read-only.");
            }

            var memberIds = await MemberIdsAsync(conversationId, cancellationToken);
            var others = memberIds.Where(id => id != senderId).ToList();
            if (await db.MemberBlocks.AnyAsync(
                    block => (block.BlockerId == senderId && others.Contains(block.BlockedId))
                        || (block.BlockedId == senderId && others.Contains(block.BlockerId)),
                    cancellationToken))
            {
                throw BlockRefusal(CircleShiftTelemetry.Surfaces.ConversationSend, conversationId);
            }

            var message = conversation.Append(Guid.NewGuid(), senderId, clientMessageId, body, clock.UtcNow);
            seat.MarkRead(message.Sequence);
            db.Messages.Add(message);

            // The notice is promised in the same transaction (outbox), so it survives a crash before delivery.
            db.MessageOutbox.Add(MessageOutboxEntry.For(message, clock.UtcNow, TimeSpan.FromSeconds(options.RelayAfterSeconds)));
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }

            logger.LogInformation(
                "Member {SenderId} stored message {Sequence} in conversation {ConversationId}",
                senderId,
                message.Sequence,
                conversationId);
            return new SendResult(MessageView.From(message), memberIds, Replayed: false);
        });
    }

    private async Task<Message?> StoredAsync(Guid senderId, Guid conversationId, Guid clientMessageId, CancellationToken cancellationToken) =>
        await db.Messages.AsNoTracking()
            .SingleOrDefaultAsync(
                message => message.ConversationId == conversationId && message.SenderId == senderId && message.ClientMessageId == clientMessageId,
                cancellationToken);

    private async Task<SendResult> ReplayAsync(Message stored, string? body, CancellationToken cancellationToken)
    {
        if (!stored.SameContent(body))
        {
            throw new DomainException(
                "message.delivery_id_reused",
                "This delivery id was already used for a different message. Use a new id per message.");
        }

        return new SendResult(MessageView.From(stored), await MemberIdsAsync(stored.ConversationId, cancellationToken), Replayed: true);
    }

    /// <summary>
    /// Runs after the commit: announces a new message and settles its outbox
    /// entry. If the notice fails, the entry stays pending for the relay; the
    /// stored message is never undone.
    /// </summary>
    private async Task DeliverAsync(SendResult result, CancellationToken cancellationToken)
    {
        if (!await NotifyAsync(result, cancellationToken))
        {
            return;
        }

        try
        {
            db.ChangeTracker.Clear();
            var entry = await db.MessageOutbox.SingleOrDefaultAsync(candidate => candidate.MessageId == result.Message.Id, cancellationToken);
            if (entry is { Status: MessageOutboxStatus.Pending })
            {
                entry.MarkDelivered(clock.UtcNow);
                await db.SaveChangesAsync(cancellationToken);
            }
        }
        catch (DbUpdateConcurrencyException)
        {
            // A relay settled it first; at most the notice went out twice.
            db.ChangeTracker.Clear();
        }
    }

    /// <summary>A failed notice is logged (exception type only) and never undoes the stored message.</summary>
    private async Task<bool> NotifyAsync(SendResult result, CancellationToken cancellationToken)
    {
        var message = result.Message;
        try
        {
            await notifier.MessageStoredAsync(NoticeFor(message, result.MemberIds), cancellationToken);
            return true;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogWarning(
                "Notice for message {Sequence} in conversation {ConversationId} failed ({ErrorType}); the outbox relay and history catch-up cover it",
                message.Sequence,
                message.ConversationId,
                error.GetType().Name);
            return false;
        }
    }

    private IQueryable<Conversation> Mine(Guid memberId) =>
        db.Conversations.AsNoTracking().Where(conversation =>
            db.ConversationMembers.Any(member => member.ConversationId == conversation.Id && member.MemberId == memberId));

    private Task<Guid?> ConversationIdOfAsync(Guid exchangeId, CancellationToken cancellationToken) =>
        db.Conversations.AsNoTracking()
            .Where(conversation => conversation.ExchangeId == exchangeId)
            .Select(conversation => (Guid?)conversation.Id)
            .SingleOrDefaultAsync(cancellationToken);

    private Task<List<Guid>> MemberIdsAsync(Guid conversationId, CancellationToken cancellationToken) =>
        db.ConversationMembers.AsNoTracking()
            .Where(member => member.ConversationId == conversationId)
            .OrderBy(member => member.MemberId)
            .Select(member => member.MemberId)
            .ToListAsync(cancellationToken);

    private async Task<ConversationView> RequireViewAsync(Guid memberId, Guid conversationId, CancellationToken cancellationToken) =>
        await FindAsync(memberId, conversationId, cancellationToken) ?? throw NotFound();

    /// <summary>Loads the page first, then exchanges, seats and names (no projection over joins).</summary>
    private async Task<List<ConversationView>> ToViewsAsync(Guid memberId, IQueryable<Conversation> conversations, CancellationToken cancellationToken)
    {
        var page = await conversations.ToListAsync(cancellationToken);
        if (page.Count == 0)
        {
            return [];
        }

        var ids = page.Select(conversation => conversation.Id).ToList();
        var exchangeIds = page.Select(conversation => conversation.ExchangeId).ToList();
        var seats = await db.ConversationMembers.AsNoTracking()
            .Where(member => ids.Contains(member.ConversationId))
            .ToListAsync(cancellationToken);
        var statuses = await db.Exchanges.AsNoTracking()
            .Where(exchange => exchangeIds.Contains(exchange.Id))
            .ToDictionaryAsync(exchange => exchange.Id, exchange => exchange.Status, cancellationToken);
        var memberIds = seats.Select(seat => seat.MemberId).Distinct().ToList();
        var names = await db.Members.AsNoTracking()
            .Where(member => memberIds.Contains(member.Id))
            .ToDictionaryAsync(member => member.Id, member => member.DisplayName, cancellationToken);

        return [.. page.Select(conversation =>
        {
            var own = seats.Single(seat => seat.ConversationId == conversation.Id && seat.MemberId == memberId);
            var others = seats
                .Where(seat => seat.ConversationId == conversation.Id && seat.MemberId != memberId)
                .OrderBy(seat => seat.MemberId)
                .Select(seat => new ConversationParticipant(seat.MemberId, names[seat.MemberId]))
                .ToList();
            var status = statuses[conversation.ExchangeId];
            return new ConversationView(
                conversation.Id,
                conversation.ExchangeId,
                status,
                Conversation.AcceptsMessages(status),
                others,
                conversation.LastSequence,
                own.LastReadSequence,
                conversation.CreatedAt,
                conversation.LastMessageAt);
        })];
    }

    private Task<bool> BlockedAsync(Guid first, Guid second, CancellationToken cancellationToken) =>
        db.MemberBlocks.AnyAsync(
            block => (block.BlockerId == first && block.BlockedId == second) || (block.BlockerId == second && block.BlockedId == first),
            cancellationToken);

    private static bool IsUniqueViolation(DbUpdateException error) =>
        error.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation };

    private static DomainException NotFound() => new("conversation.not_found", "No conversation with this id.");

    /// <summary>Counts and logs a refusal caused by a block (ids and surface only), without saying who blocked whom.</summary>
    private DomainException BlockRefusal(string surface, Guid subjectId)
    {
        CircleShiftTelemetry.BlockRefused(surface);
        logger.LogInformation("Block refused {Surface} on {SubjectId}", surface, subjectId);
        return Unavailable();
    }

    private static DomainException Unavailable() =>
        new("conversation.unavailable", "You can't send messages in this conversation.");
}

public sealed record ConversationParticipant(Guid Id, string DisplayName);

public sealed record ConversationView(
    Guid Id,
    Guid ExchangeId,
    ExchangeStatus ExchangeStatus,
    bool AcceptsMessages,
    IReadOnlyList<ConversationParticipant> Others,
    long LastSequence,
    long LastReadSequence,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastMessageAt)
{
    public long Unread => Math.Max(0, LastSequence - LastReadSequence);
}

public sealed record ConversationPage(IReadOnlyList<ConversationView> Items, int Total, int Limit, int Offset);

public sealed record MessageView(
    Guid Id,
    Guid ConversationId,
    long Sequence,
    Guid SenderId,
    Guid ClientMessageId,
    string Body,
    DateTimeOffset CreatedAt)
{
    public static MessageView From(Message message) =>
        new(message.Id, message.ConversationId, message.Sequence, message.SenderId, message.ClientMessageId, message.Body, message.CreatedAt);
}

/// <param name="HasMore">With <c>after</c>: newer messages follow this page. Otherwise: older messages precede it.</param>
public sealed record MessagePage(IReadOnlyList<MessageView> Items, bool HasMore, long LastSequence);

public sealed record SendResult(MessageView Message, IReadOnlyList<Guid> MemberIds, bool Replayed);
