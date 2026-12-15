using System.ComponentModel.DataAnnotations;
using CircleShift.Api.Authorization;
using CircleShift.Api.Errors;
using CircleShift.Domain.Circles;
using CircleShift.Infrastructure.Circles;
using CircleShift.Infrastructure.Skills;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CircleShift.Api.Controllers;

/// <summary>
/// Circles and their events. Hosting a circle needs <c>circles.manage</c> and
/// a profile other members can see; only the circle's organizer (still holding
/// <c>circles.manage</c>) schedules and cancels its events. Members join and
/// leave, and members take and give back event seats. A circle is 404 to
/// anyone who blocked its organizer or was blocked by them.
/// </summary>
[ApiController]
[Route("api/v1")]
[Produces("application/json")]
public sealed class CirclesController(CircleService circles) : ControllerBase
{
    [HttpGet("circles")]
    public async Task<ActionResult<CirclePageResponse>> List(
        [FromQuery] string? topic,
        [FromQuery] bool mine,
        [FromQuery] int? limit,
        [FromQuery] int? offset,
        CancellationToken cancellationToken)
    {
        Domain.Skills.SkillCategory? wanted = null;
        if (!string.IsNullOrWhiteSpace(topic))
        {
            if (!SkillCatalogService.TryParseCategory(topic, out var parsed))
            {
                return Invalid("circle.topic_invalid", "Filter by one of the catalog categories.");
            }

            wanted = parsed;
        }

        var page = await circles.ListAsync(User.RequireMemberId(), wanted, mine, limit, offset, cancellationToken);
        return Ok(new CirclePageResponse([.. page.Items.Select(CircleResponse.From)], page.Total, page.Limit, page.Offset));
    }

    [HttpPost("circles")]
    [Authorize(Policy = Permissions.CirclesManage)]
    [ProducesResponseType<CircleResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ApiError>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<CircleResponse>> Create(CreateCircleRequest request, CancellationToken cancellationToken)
    {
        if (!SkillCatalogService.TryParseCategory(request.Topic, out var topic))
        {
            return Invalid("circle.topic_invalid", "Choose one of the catalog categories as the topic.");
        }

        var created = await circles.CreateAsync(User.RequireMemberId(), request.Name, topic, request.Description, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, CircleResponse.From(created));
    }

    [HttpGet("circles/{circleId:guid}")]
    public async Task<ActionResult<CircleResponse>> Get(Guid circleId, CancellationToken cancellationToken) =>
        Ok(CircleResponse.From(await circles.GetAsync(User.RequireMemberId(), circleId, cancellationToken)));

    /// <summary>Joins the circle: 201 when the caller joined now, 200 when they already were a member.</summary>
    [HttpPut("circles/{circleId:guid}/membership")]
    [ProducesResponseType<CircleResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<CircleResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<CircleResponse>> Join(Guid circleId, CancellationToken cancellationToken)
    {
        var result = await circles.JoinAsync(User.RequireMemberId(), circleId, cancellationToken);
        var body = CircleResponse.From(result.Circle);
        return result.Joined ? StatusCode(StatusCodes.Status201Created, body) : Ok(body);
    }

    /// <summary>Leaves the circle and gives back seats at events that have not started; leaving twice is fine.</summary>
    [HttpDelete("circles/{circleId:guid}/membership")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ApiError>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Leave(Guid circleId, CancellationToken cancellationToken)
    {
        await circles.LeaveAsync(User.RequireMemberId(), circleId, cancellationToken);
        return NoContent();
    }

    /// <summary>Active members, for members only. Hidden and blocked profiles are counted, not named.</summary>
    [HttpGet("circles/{circleId:guid}/members")]
    [ProducesResponseType<RosterResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<RosterResponse>> Members(Guid circleId, CancellationToken cancellationToken)
    {
        var roster = await circles.RosterAsync(User.RequireMemberId(), circleId, cancellationToken);
        return Ok(new RosterResponse(
            [.. roster.Members.Select(entry => new RosterEntryResponse(entry.MemberId, entry.DisplayName, entry.Role.ToName(), entry.JoinedAt))],
            roster.NotListed));
    }

    [HttpGet("circles/{circleId:guid}/events")]
    public async Task<ActionResult<IReadOnlyList<EventResponse>>> Events(
        Guid circleId,
        [FromQuery] string? when,
        [FromQuery] int? limit,
        CancellationToken cancellationToken)
    {
        if (when is not (null or "" or "upcoming" or "past"))
        {
            return Invalid("event.when_invalid", "List upcoming or past events.");
        }

        var events = await circles.ListEventsAsync(User.RequireMemberId(), circleId, when != "past", limit, cancellationToken);
        return Ok(events.Select(EventResponse.From).ToList());
    }

    [HttpPost("circles/{circleId:guid}/events")]
    [Authorize(Policy = Permissions.CirclesManage)]
    [ProducesResponseType<EventResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ApiError>(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<EventResponse>> Schedule(Guid circleId, ScheduleEventRequest request, CancellationToken cancellationToken)
    {
        var scheduled = await circles.ScheduleEventAsync(
            User.RequireMemberId(),
            circleId,
            request.Title,
            request.Description,
            request.StartAt,
            request.Minutes,
            request.Capacity,
            cancellationToken);
        return StatusCode(StatusCodes.Status201Created, EventResponse.From(scheduled));
    }

    [HttpGet("circle-events/{eventId:guid}")]
    public async Task<ActionResult<EventResponse>> Event(Guid eventId, CancellationToken cancellationToken) =>
        Ok(EventResponse.From(await circles.GetEventAsync(User.RequireMemberId(), eventId, cancellationToken)));

    [HttpPost("circle-events/{eventId:guid}/cancel")]
    [Authorize(Policy = Permissions.CirclesManage)]
    [ProducesResponseType<EventResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ApiError>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<EventResponse>> Cancel(Guid eventId, CancelEventRequest request, CancellationToken cancellationToken) =>
        Ok(EventResponse.From(await circles.CancelEventAsync(User.RequireMemberId(), eventId, request.Version, cancellationToken)));

    /// <summary>Takes a seat: 201 for a new seat, 200 when the caller already held one, 409 <c>event.full</c> when none is left.</summary>
    [HttpPut("circle-events/{eventId:guid}/reservation")]
    [ProducesResponseType<EventResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<EventResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<EventResponse>> Reserve(Guid eventId, CancellationToken cancellationToken)
    {
        var result = await circles.ReserveAsync(User.RequireMemberId(), eventId, cancellationToken);
        var body = EventResponse.From(result.Event);
        return result.Reserved ? StatusCode(StatusCodes.Status201Created, body) : Ok(body);
    }

    /// <summary>Gives the caller's seat back before the event starts.</summary>
    [HttpDelete("circle-events/{eventId:guid}/reservation")]
    [ProducesResponseType<EventResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<EventResponse>> Release(Guid eventId, CancellationToken cancellationToken) =>
        Ok(EventResponse.From(await circles.ReleaseAsync(User.RequireMemberId(), eventId, cancellationToken)));

    private UnprocessableEntityObjectResult Invalid(string code, string message) =>
        UnprocessableEntity(ApiErrors.For(HttpContext, code, message));
}

public sealed record CreateCircleRequest([Required] string Name, [Required] string Topic, string? Description);

public sealed record ScheduleEventRequest([Required] string Title, string? Description, DateTimeOffset StartAt, int Minutes, int Capacity);

public sealed record CancelEventRequest([Range(1, int.MaxValue)] int Version);

public sealed record CircleResponse(
    Guid Id,
    string Name,
    string Topic,
    string Description,
    Guid OrganizerId,
    string? OrganizerName,
    int MemberCount,
    string? MyRole,
    DateTimeOffset? NextEventAt,
    DateTimeOffset CreatedAt)
{
    public static CircleResponse From(CircleView view) => new(
        view.Circle.Id,
        view.Circle.Name,
        view.Circle.Topic.ToString().ToLowerInvariant(),
        view.Circle.Description,
        view.Circle.OrganizerId,
        view.OrganizerName,
        view.MemberCount,
        view.ViewerRole?.ToName(),
        view.NextEventAt,
        view.Circle.CreatedAt);
}

public sealed record CirclePageResponse(IReadOnlyList<CircleResponse> Items, int Total, int Limit, int Offset);

public sealed record RosterEntryResponse(Guid MemberId, string DisplayName, string Role, DateTimeOffset JoinedAt);

public sealed record RosterResponse(IReadOnlyList<RosterEntryResponse> Members, int NotListed);

/// <summary>An event as one member sees it: seat counts, never who holds the seats.</summary>
public sealed record EventResponse(
    Guid Id,
    Guid CircleId,
    string CircleName,
    string Title,
    string Description,
    DateTimeOffset StartAt,
    DateTimeOffset EndAt,
    int Minutes,
    int Capacity,
    int Reserved,
    int SeatsLeft,
    string Status,
    int Version,
    bool Started,
    bool Reservable,
    bool MyReservation,
    bool IsMember,
    bool IsOrganizer)
{
    public static EventResponse From(EventView view) => new(
        view.Event.Id,
        view.Event.CircleId,
        view.CircleName,
        view.Event.Title,
        view.Event.Description,
        view.Event.StartAt,
        view.Event.EndAt,
        view.Event.Minutes,
        view.Event.Capacity,
        view.Event.ReservedCount,
        view.Event.SeatsLeft,
        view.Event.Status.ToName(),
        view.Event.Version,
        view.Started,
        view.ViewerIsMember && !view.ViewerReserved && !view.Started && view.Event.SeatsLeft > 0,
        view.ViewerReserved,
        view.ViewerIsMember,
        view.ViewerIsOrganizer);
}
