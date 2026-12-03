using System.ComponentModel.DataAnnotations;
using CircleShift.Api.Authorization;
using CircleShift.Api.Errors;
using CircleShift.Domain.Exchanges;
using CircleShift.Domain.Posts;
using CircleShift.Infrastructure.Exchanges;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CircleShift.Api.Controllers;

/// <summary>
/// Exchange invitations. Only the two participants can see an exchange;
/// anyone else gets 404 <c>exchange.not_found</c>. Every step sends the
/// <c>version</c> it was based on and gets 409 <c>exchange.stale_version</c>
/// if the exchange moved on; each step is recorded in the audit trail.
/// </summary>
[ApiController]
[Route("api/v1/exchanges")]
[Produces("application/json")]
public sealed class ExchangesController(ExchangeService exchanges) : ControllerBase
{
    /// <summary>The caller's exchanges; <c>role</c> is <c>sent</c> or <c>received</c>.</summary>
    [HttpGet]
    [ProducesResponseType<ExchangeListResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<ExchangeListResponse>> List(
        [FromQuery] string? role,
        [FromQuery] string? status,
        [FromQuery] int? limit,
        [FromQuery] int? offset,
        CancellationToken cancellationToken)
    {
        ExchangeRole? wantedRole = null;
        if (!string.IsNullOrWhiteSpace(role))
        {
            switch (role.Trim().ToLowerInvariant())
            {
                case "sent":
                    wantedRole = ExchangeRole.Sent;
                    break;
                case "received":
                    wantedRole = ExchangeRole.Received;
                    break;
                default:
                    return Invalid("exchanges.role_invalid", "Filter by sent or received.");
            }
        }

        ExchangeStatus? wantedStatus = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!ExchangeStatuses.TryParse(status, out var parsed))
            {
                return Invalid("exchanges.status_invalid", "Unknown exchange status.");
            }

            wantedStatus = parsed;
        }

        var page = await exchanges.ListAsync(User.RequireMemberId(), wantedRole, wantedStatus, limit, offset, cancellationToken);
        return Ok(new ExchangeListResponse([.. page.Items.Select(ExchangeResponse.From)], page.Total, page.Limit, page.Offset));
    }

    [HttpGet("{exchangeId:guid}")]
    [ProducesResponseType<ExchangeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ExchangeResponse>> Get(Guid exchangeId, CancellationToken cancellationToken) =>
        await exchanges.FindAsync(User.RequireMemberId(), exchangeId, cancellationToken) is { } exchange
            ? Ok(ExchangeResponse.From(exchange))
            : NotFound(ApiErrors.For(HttpContext, "exchange.not_found", "No exchange with this id."));

    /// <summary>Invites the author of a published post to exchange one session. The invitation expires after 7 days without an answer.</summary>
    [HttpPost]
    [Authorize(Policy = Permissions.ExchangesParticipate)]
    [ProducesResponseType<ExchangeResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ApiError>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiError>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ApiError>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<ExchangeResponse>> Invite(InviteRequest request, CancellationToken cancellationToken)
    {
        var exchange = await exchanges.InviteAsync(User.RequireMemberId(), request.PostId, request.Message, cancellationToken);
        return CreatedAtAction(nameof(Get), new { exchangeId = exchange.Id }, ExchangeResponse.From(exchange));
    }

    [HttpPost("{exchangeId:guid}/accept")]
    [Authorize(Policy = Permissions.ExchangesParticipate)]
    [ProducesResponseType<ExchangeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ApiError>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiError>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ExchangeResponse>> Accept(Guid exchangeId, ExchangeVersionRequest request, CancellationToken cancellationToken) =>
        Ok(ExchangeResponse.From(await exchanges.AcceptAsync(User.RequireMemberId(), exchangeId, request.Version, cancellationToken)));

    [HttpPost("{exchangeId:guid}/decline")]
    [Authorize(Policy = Permissions.ExchangesParticipate)]
    [ProducesResponseType<ExchangeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ApiError>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiError>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ExchangeResponse>> Decline(Guid exchangeId, ExchangeStepRequest request, CancellationToken cancellationToken) =>
        Ok(ExchangeResponse.From(await exchanges.DeclineAsync(User.RequireMemberId(), exchangeId, request.Version, request.Reason, cancellationToken)));

    [HttpPost("{exchangeId:guid}/cancel")]
    [Authorize(Policy = Permissions.ExchangesParticipate)]
    [ProducesResponseType<ExchangeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ApiError>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiError>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ExchangeResponse>> Cancel(Guid exchangeId, ExchangeStepRequest request, CancellationToken cancellationToken) =>
        Ok(ExchangeResponse.From(await exchanges.CancelAsync(User.RequireMemberId(), exchangeId, request.Version, request.Reason, cancellationToken)));

    /// <summary>Every step of the exchange, oldest first.</summary>
    [HttpGet("{exchangeId:guid}/events")]
    [ProducesResponseType<IReadOnlyList<ExchangeEventResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<ExchangeEventResponse>>> Events(Guid exchangeId, CancellationToken cancellationToken) =>
        Ok((await exchanges.EventsAsync(User.RequireMemberId(), exchangeId, cancellationToken)).Select(ExchangeEventResponse.From).ToList());

    /// <summary>
    /// Tentative slots where both participants' weekly availability overlaps.
    /// Each slot is given in UTC and in both members' own zones; nothing is booked.
    /// </summary>
    [HttpGet("{exchangeId:guid}/slot-suggestions")]
    [ProducesResponseType<SlotSuggestionsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiError>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ApiError>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<SlotSuggestionsResponse>> SuggestSlots(
        Guid exchangeId,
        [FromQuery] int? days,
        [FromQuery] int? limit,
        CancellationToken cancellationToken) =>
        Ok(SlotSuggestionsResponse.From(await exchanges.SuggestSlotsAsync(User.RequireMemberId(), exchangeId, days, limit, cancellationToken)));

    private UnprocessableEntityObjectResult Invalid(string code, string message) =>
        UnprocessableEntity(ApiErrors.For(HttpContext, code, message));
}

public sealed record InviteRequest(Guid PostId, string? Message);

public sealed record ExchangeVersionRequest([Range(1, int.MaxValue)] int Version);

public sealed record ExchangeStepRequest([Range(1, int.MaxValue)] int Version, string? Reason);

public sealed record ExchangeParticipantResponse(Guid Id, string DisplayName);

public sealed record ExchangePostResponse(Guid Id, string Kind, string Title);

public sealed record ExchangeResponse(
    Guid Id,
    string Status,
    int Version,
    ExchangePostResponse Post,
    ExchangeParticipantResponse Requester,
    ExchangeParticipantResponse Recipient,
    Guid ProviderId,
    int SessionMinutes,
    string Message,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? RespondedAt)
{
    public static ExchangeResponse From(ExchangeView exchange) => new(
        exchange.Id,
        exchange.Status.ToName(),
        exchange.Version,
        new ExchangePostResponse(exchange.Post.Id, exchange.Post.Kind.ToName(), exchange.Post.Title),
        new ExchangeParticipantResponse(exchange.Requester.Id, exchange.Requester.DisplayName),
        new ExchangeParticipantResponse(exchange.Recipient.Id, exchange.Recipient.DisplayName),
        exchange.ProviderId,
        exchange.SessionMinutes,
        exchange.Message,
        exchange.CreatedAt,
        exchange.UpdatedAt,
        exchange.ExpiresAt,
        exchange.RespondedAt);
}

public sealed record ExchangeListResponse(IReadOnlyList<ExchangeResponse> Items, int Total, int Limit, int Offset);

public sealed record ExchangeEventResponse(int Version, Guid? ActorId, string? FromStatus, string ToStatus, string? Reason, DateTimeOffset OccurredAt)
{
    public static ExchangeEventResponse From(ExchangeEventView item) =>
        new(item.Version, item.ActorId, item.FromStatus?.ToName(), item.ToStatus.ToName(), item.Reason, item.OccurredAt);
}

public sealed record ParticipantZoneResponse(Guid MemberId, string TimeZoneId, bool HasAvailability);

/// <summary>A suggested slot in UTC and as each participant's wall clock shows it (with that zone's offset).</summary>
public sealed record SlotResponse(
    DateTimeOffset Start,
    DateTimeOffset End,
    DateTimeOffset RequesterStart,
    DateTimeOffset RequesterEnd,
    DateTimeOffset RecipientStart,
    DateTimeOffset RecipientEnd,
    bool ClockChange);

public sealed record SlotSuggestionsResponse(
    int SessionMinutes,
    DateTimeOffset WindowStart,
    DateTimeOffset WindowEnd,
    ParticipantZoneResponse Requester,
    ParticipantZoneResponse Recipient,
    IReadOnlyList<SlotResponse> Slots)
{
    public static SlotSuggestionsResponse From(SlotSuggestions suggestions)
    {
        var requesterZone = TimeZoneInfo.FindSystemTimeZoneById(suggestions.Requester.TimeZoneId);
        var recipientZone = TimeZoneInfo.FindSystemTimeZoneById(suggestions.Recipient.TimeZoneId);
        return new SlotSuggestionsResponse(
            suggestions.SessionMinutes,
            suggestions.From,
            suggestions.To,
            new ParticipantZoneResponse(suggestions.Requester.MemberId, suggestions.Requester.TimeZoneId, suggestions.Requester.HasAvailability),
            new ParticipantZoneResponse(suggestions.Recipient.MemberId, suggestions.Recipient.TimeZoneId, suggestions.Recipient.HasAvailability),
            [.. suggestions.Slots.Select(slot => new SlotResponse(
                slot.Start,
                slot.End,
                TimeZoneInfo.ConvertTime(slot.Start, requesterZone),
                TimeZoneInfo.ConvertTime(slot.End, requesterZone),
                TimeZoneInfo.ConvertTime(slot.Start, recipientZone),
                TimeZoneInfo.ConvertTime(slot.End, recipientZone),
                slot.ClockChange))]);
    }
}
