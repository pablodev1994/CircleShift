using System.ComponentModel.DataAnnotations;
using CircleShift.Api.Authorization;
using CircleShift.Api.Errors;
using CircleShift.Domain.Exchanges;
using CircleShift.Domain.Messaging;
using CircleShift.Infrastructure.Messaging;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CircleShift.Api.Controllers;

/// <summary>
/// Conversations between the two members of an accepted exchange. Anyone
/// else gets 404 <c>conversation.not_found</c>. Sending here works like the
/// hub's <c>SendMessage</c> (for clients without a live connection): the
/// message is stored, then announced.
/// </summary>
[ApiController]
[Route("api/v1/conversations")]
[Produces("application/json")]
public sealed class ConversationsController(ConversationService conversations) : ControllerBase
{
    /// <summary>The caller's conversations, most recent activity first.</summary>
    [HttpGet]
    [ProducesResponseType<ConversationListResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<ConversationListResponse>> List([FromQuery] int? limit, [FromQuery] int? offset, CancellationToken cancellationToken)
    {
        var page = await conversations.ListAsync(User.RequireMemberId(), limit, offset, cancellationToken);
        return Ok(new ConversationListResponse([.. page.Items.Select(ConversationResponse.From)], page.Total, page.Limit, page.Offset));
    }

    [HttpGet("{conversationId:guid}")]
    [ProducesResponseType<ConversationResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ConversationResponse>> Get(Guid conversationId, CancellationToken cancellationToken) =>
        await conversations.FindAsync(User.RequireMemberId(), conversationId, cancellationToken) is { } conversation
            ? Ok(ConversationResponse.From(conversation))
            : NotFound(ApiErrors.For(HttpContext, "conversation.not_found", "No conversation with this id."));

    /// <summary>Opens the conversation of an accepted exchange (201), or returns the one already open (200).</summary>
    [HttpPost]
    [Authorize(Policy = Permissions.ExchangesParticipate)]
    [ProducesResponseType<ConversationResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ConversationResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiError>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ConversationResponse>> Open(OpenConversationRequest request, CancellationToken cancellationToken)
    {
        var (conversation, created) = await conversations.OpenForExchangeAsync(User.RequireMemberId(), request.ExchangeId, cancellationToken);
        var response = ConversationResponse.From(conversation);
        return created
            ? CreatedAtAction(nameof(Get), new { conversationId = conversation.Id }, response)
            : Ok(response);
    }

    /// <summary>
    /// A page of messages, oldest first. <c>after=N</c> returns what follows
    /// sequence N (catch-up after a reconnect; <c>hasMore</c> = newer ones
    /// remain); otherwise the newest messages before <c>before=N</c> (or the
    /// newest of all; <c>hasMore</c> = older ones remain).
    /// </summary>
    [HttpGet("{conversationId:guid}/messages")]
    [ProducesResponseType<MessagePageResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiError>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<MessagePageResponse>> History(
        Guid conversationId,
        [FromQuery] long? after,
        [FromQuery] long? before,
        [FromQuery] int? limit,
        CancellationToken cancellationToken)
    {
        var page = await conversations.HistoryAsync(User.RequireMemberId(), conversationId, after, before, limit, cancellationToken);
        return Ok(new MessagePageResponse([.. page.Items.Select(MessageResponse.From)], page.HasMore, page.LastSequence));
    }

    /// <summary>Moves the caller's read position forward (never back, capped at the newest message).</summary>
    [HttpPut("{conversationId:guid}/read")]
    [ProducesResponseType<ConversationResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiError>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<ConversationResponse>> MarkRead(Guid conversationId, MarkReadRequest request, CancellationToken cancellationToken) =>
        Ok(ConversationResponse.From(
            await conversations.MarkReadAsync(User.RequireMemberId(), conversationId, request.Sequence!.Value, cancellationToken)));

    /// <summary>
    /// Sends a message (201). Retrying with the same <c>clientMessageId</c>
    /// returns the stored message (200, <c>replayed: true</c>); the same id with
    /// other text is 409 <c>message.delivery_id_reused</c>.
    /// </summary>
    [HttpPost("{conversationId:guid}/messages")]
    [Authorize(Policy = Permissions.ExchangesParticipate)]
    [ProducesResponseType<SentMessageResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<SentMessageResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiError>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ApiError>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<SentMessageResponse>> Send(Guid conversationId, SendMessageRequest request, CancellationToken cancellationToken)
    {
        var result = await conversations.SendAsync(User.RequireMemberId(), conversationId, request.ClientMessageId, request.Body, cancellationToken);
        var response = SentMessageResponse.From(result);
        return result.Replayed ? Ok(response) : StatusCode(StatusCodes.Status201Created, response);
    }
}

public sealed record OpenConversationRequest([Required] Guid ExchangeId);

public sealed record MarkReadRequest([Required] long? Sequence);

public sealed record MessagePageResponse(IReadOnlyList<MessageResponse> Items, bool HasMore, long LastSequence);

public sealed record SendMessageRequest(
    [Required] Guid ClientMessageId,
    [Required(AllowEmptyStrings = true)][MaxLength(Message.BodyMaxLength * 2)] string Body);

public sealed record ConversationParticipantResponse(Guid Id, string DisplayName);

public sealed record ConversationResponse(
    Guid Id,
    Guid ExchangeId,
    string ExchangeStatus,
    bool AcceptsMessages,
    IReadOnlyList<ConversationParticipantResponse> Others,
    long LastSequence,
    long LastReadSequence,
    long Unread,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastMessageAt)
{
    public static ConversationResponse From(ConversationView view) => new(
        view.Id,
        view.ExchangeId,
        view.ExchangeStatus.ToName(),
        view.AcceptsMessages,
        [.. view.Others.Select(other => new ConversationParticipantResponse(other.Id, other.DisplayName))],
        view.LastSequence,
        view.LastReadSequence,
        view.Unread,
        view.CreatedAt,
        view.LastMessageAt);
}

public sealed record ConversationListResponse(IReadOnlyList<ConversationResponse> Items, int Total, int Limit, int Offset);

public sealed record MessageResponse(
    Guid Id,
    Guid ConversationId,
    long Sequence,
    Guid SenderId,
    Guid ClientMessageId,
    string Body,
    DateTimeOffset CreatedAt)
{
    public static MessageResponse From(MessageView view) =>
        new(view.Id, view.ConversationId, view.Sequence, view.SenderId, view.ClientMessageId, view.Body, view.CreatedAt);
}

public sealed record SentMessageResponse(MessageResponse Message, bool Replayed)
{
    public static SentMessageResponse From(SendResult result) => new(MessageResponse.From(result.Message), result.Replayed);
}
