using System.ComponentModel.DataAnnotations;
using System.Globalization;
using CircleShift.Api.Authorization;
using CircleShift.Api.Errors;
using CircleShift.Domain.Availability;
using CircleShift.Infrastructure.Exchanges;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CircleShift.Api.Controllers;

/// <summary>
/// The caller's weekly availability: local times plus an IANA zone. It is
/// private; other members only see slots suggested from the overlap.
/// </summary>
[ApiController]
[Route("api/v1/members/me/availability")]
[Produces("application/json")]
public sealed class AvailabilityController(AvailabilityService availability) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<AvailabilityResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<AvailabilityResponse>> GetOwn(CancellationToken cancellationToken) =>
        Ok(AvailabilityResponse.From(await availability.GetOwnAsync(User.RequireMemberId(), cancellationToken)));

    /// <summary>Replaces the whole week. Times are <c>HH:mm</c> in 15-minute steps; <c>end</c> may be <c>24:00</c>.</summary>
    [HttpPut]
    [Authorize(Policy = Permissions.ExchangesParticipate)]
    [ProducesResponseType<AvailabilityResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<AvailabilityResponse>> ReplaceOwn(AvailabilityRequest request, CancellationToken cancellationToken)
    {
        var windows = new List<WindowTimes>();
        foreach (var window in request.Windows ?? [])
        {
            if (window is null || !AvailabilityFormat.TryParseDay(window.Day, out var day))
            {
                return Invalid("availability.day_invalid", "Use a weekday such as monday.");
            }

            if (!AvailabilityFormat.TryParseTime(window.Start, out var start) || !AvailabilityFormat.TryParseTime(window.End, out var end))
            {
                return Invalid("availability.time_invalid", "Use times such as 18:30, between 00:00 and 24:00.");
            }

            windows.Add(new WindowTimes(day, start, end));
        }

        var saved = await availability.ReplaceOwnAsync(User.RequireMemberId(), request.TimeZoneId, windows, cancellationToken);
        return Ok(AvailabilityResponse.From(saved));
    }

    private UnprocessableEntityObjectResult Invalid(string code, string message) =>
        UnprocessableEntity(ApiErrors.For(HttpContext, code, message));
}

public sealed record AvailabilityWindowDto(string Day, string Start, string End);

public sealed record AvailabilityRequest([Required] string TimeZoneId, IReadOnlyList<AvailabilityWindowDto>? Windows);

public sealed record AvailabilityResponse(string TimeZoneId, IReadOnlyList<AvailabilityWindowDto> Windows)
{
    public static AvailabilityResponse From(WeeklyAvailability week) => new(
        week.TimeZoneId,
        [.. week.Windows.Select(window => new AvailabilityWindowDto(
            AvailabilityFormat.DayName(window.Day),
            AvailabilityFormat.Time(window.StartMinute),
            AvailabilityFormat.Time(window.EndMinute)))]);
}

/// <summary>Weekday names and <c>HH:mm</c> times as the API writes them.</summary>
public static class AvailabilityFormat
{
    public static string DayName(DayOfWeek day) => day.ToString().ToLowerInvariant();

    public static bool TryParseDay(string? name, out DayOfWeek day)
    {
        var trimmed = name?.Trim();
        if (!string.IsNullOrEmpty(trimmed)
            && trimmed.All(char.IsAsciiLetter)
            && Enum.TryParse(trimmed, ignoreCase: true, out day))
        {
            return true;
        }

        day = default;
        return false;
    }

    public static string Time(int minutes) =>
        string.Create(CultureInfo.InvariantCulture, $"{minutes / 60:00}:{minutes % 60:00}");

    /// <summary>Strict <c>HH:mm</c>, 00:00–24:00.</summary>
    public static bool TryParseTime(string? text, out int minutes)
    {
        minutes = 0;
        var value = text?.Trim();
        if (value is not { Length: 5 } || value[2] != ':'
            || !int.TryParse(value.AsSpan(0, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var hours)
            || !int.TryParse(value.AsSpan(3, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var mins)
            || mins > 59
            || hours > 24
            || (hours == 24 && mins != 0))
        {
            return false;
        }

        minutes = (hours * 60) + mins;
        return true;
    }
}
