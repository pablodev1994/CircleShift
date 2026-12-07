using System.ComponentModel.DataAnnotations;
using CircleShift.Api.Authorization;
using CircleShift.Api.Errors;
using CircleShift.Domain.Sessions;
using CircleShift.Infrastructure.Credits;
using CircleShift.Infrastructure.Sessions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CircleShift.Api.Controllers;

/// <summary>
/// Booked sessions of accepted exchanges. Only the two participants can see a
/// session; anyone else gets 404 <c>session.not_found</c>. Booking sends the
/// exchange <c>version</c> it was based on, like every other exchange step.
/// </summary>
[ApiController]
[Route("api/v1/sessions")]
[Produces("application/json")]
public sealed class SessionsController(SessionService sessions, SettlementService settlement) : ControllerBase
{
    /// <summary>The caller's sessions, soonest first; filter by <c>exchangeId</c> or <c>status</c>.</summary>
    [HttpGet]
    [ProducesResponseType<SessionListResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<SessionListResponse>> List(
        [FromQuery] Guid? exchangeId,
        [FromQuery] string? status,
        [FromQuery] int? limit,
        [FromQuery] int? offset,
        CancellationToken cancellationToken)
    {
        SessionStatus? wantedStatus = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!SessionStatuses.TryParse(status, out var parsed))
            {
                return UnprocessableEntity(ApiErrors.For(HttpContext, "sessions.status_invalid", "Unknown session status."));
            }

            wantedStatus = parsed;
        }

        var page = await sessions.ListAsync(User.RequireMemberId(), exchangeId, wantedStatus, limit, offset, cancellationToken);
        return Ok(new SessionListResponse([.. page.Items.Select(SessionResponse.From)], page.Total, page.Limit, page.Offset));
    }

    [HttpGet("{sessionId:guid}")]
    [ProducesResponseType<SessionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<SessionResponse>> Get(Guid sessionId, CancellationToken cancellationToken) =>
        await sessions.FindAsync(User.RequireMemberId(), sessionId, cancellationToken) is { } session
            ? Ok(SessionResponse.From(session))
            : NotFound(ApiErrors.For(HttpContext, "session.not_found", "No session with this id."));

    /// <summary>
    /// Books a session for an accepted exchange. <c>start</c> is a UTC quarter
    /// hour 12 hours to 28 days ahead, inside both members' weekly
    /// availability, when neither member is booked already. The exchange
    /// moves to <c>scheduled</c>.
    /// </summary>
    [HttpPost]
    [Authorize(Policy = Permissions.ExchangesParticipate)]
    [ProducesResponseType<SessionResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ApiError>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiError>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ApiError>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<SessionResponse>> Schedule(ScheduleSessionRequest request, CancellationToken cancellationToken)
    {
        var session = await sessions.ScheduleAsync(
            User.RequireMemberId(),
            request.ExchangeId,
            request.ExchangeVersion,
            request.Start!.Value,
            cancellationToken);
        return CreatedAtAction(nameof(Get), new { sessionId = session.Id }, SessionResponse.From(session));
    }

    /// <summary>
    /// Confirms, as one of its two members, that the session took place, once
    /// it has ended. The second confirmation completes the session and the
    /// exchange and settles the credits in the same transaction: the learner
    /// spends the session's minutes and the provider earns them, once.
    /// Confirming again returns the session unchanged (200) whatever
    /// <c>revision</c> is sent, so retries are safe.
    /// </summary>
    [HttpPost("{sessionId:guid}/confirm-completion")]
    [Authorize(Policy = Permissions.ExchangesParticipate)]
    [ProducesResponseType<SessionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiError>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<SessionResponse>> ConfirmCompletion(
        Guid sessionId,
        ConfirmCompletionRequest request,
        CancellationToken cancellationToken)
    {
        var memberId = User.RequireMemberId();
        var outcome = await settlement.ConfirmCompletionAsync(memberId, sessionId, request.Revision, cancellationToken);
        var session = await sessions.FindAsync(memberId, sessionId, cancellationToken)
            ?? throw new InvalidOperationException("A confirmed session disappeared.");
        Response.Headers["CircleShift-Completion"] = outcome.ToString().ToLowerInvariant();
        return Ok(SessionResponse.From(session));
    }
}

public sealed record ConfirmCompletionRequest([Range(1, int.MaxValue)] int Revision);

public sealed record ScheduleSessionRequest(
    Guid ExchangeId,
    [Range(1, int.MaxValue)] int ExchangeVersion,
    [Required] DateTimeOffset? Start);

/// <summary>A participant with the session's times on their own wall clock (with that zone's offset).</summary>
public sealed record SessionParticipantResponse(
    Guid Id,
    string DisplayName,
    string TimeZoneId,
    DateTimeOffset LocalStart,
    DateTimeOffset LocalEnd);

public sealed record SessionConfirmationResponse(Guid MemberId, DateTimeOffset ConfirmedAt);

public sealed record SessionResponse(
    Guid Id,
    Guid ExchangeId,
    string Status,
    int Revision,
    SessionParticipantResponse Provider,
    SessionParticipantResponse Learner,
    DateTimeOffset Start,
    DateTimeOffset End,
    int Minutes,
    Guid ScheduledById,
    IReadOnlyList<SessionConfirmationResponse> Confirmations,
    bool ConfirmedByMe,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset? CancelledAt,
    string Settlement,
    SessionSettlementResponse? SettlementJournal)
{
    public static SessionResponse From(SessionView session) => new(
        session.Id,
        session.ExchangeId,
        session.Status.ToName(),
        session.Revision,
        Participant(session.Provider, session),
        Participant(session.Learner, session),
        session.StartAt,
        session.EndAt,
        session.Minutes,
        session.ScheduledById,
        [.. session.Confirmations.Select(confirmation => new SessionConfirmationResponse(confirmation.MemberId, confirmation.ConfirmedAt))],
        session.ConfirmedByMe,
        session.CreatedAt,
        session.CompletedAt,
        session.CancelledAt,
        SettlementState(session),
        session.Settlement is { } journal ? new SessionSettlementResponse(journal.JournalId, journal.PostedAt) : null);

    /// <summary>
    /// <c>awaiting_confirmations</c> while booked, <c>settled</c> once the
    /// credits moved, <c>not_settled</c> for a cancelled session (nothing moves).
    /// </summary>
    private static string SettlementState(SessionView session) => session switch
    {
        { Settlement: not null } => "settled",
        { Status: SessionStatus.Cancelled } => "not_settled",
        _ => "awaiting_confirmations",
    };

    private static SessionParticipantResponse Participant(SessionParticipant participant, SessionView session)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(participant.TimeZoneId);
        return new SessionParticipantResponse(
            participant.Id,
            participant.DisplayName,
            participant.TimeZoneId,
            TimeZoneInfo.ConvertTime(session.StartAt, zone),
            TimeZoneInfo.ConvertTime(session.EndAt, zone));
    }
}

public sealed record SessionSettlementResponse(Guid JournalId, DateTimeOffset PostedAt);

public sealed record SessionListResponse(IReadOnlyList<SessionResponse> Items, int Total, int Limit, int Offset);
