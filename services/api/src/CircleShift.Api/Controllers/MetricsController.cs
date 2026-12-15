using CircleShift.Api.Authorization;
using CircleShift.Api.Errors;
using CircleShift.Domain.Metrics;
using CircleShift.Infrastructure.Metrics;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CircleShift.Api.Controllers;

/// <summary>
/// Community activity in aggregate, for coordinators and admins
/// (<c>metrics.view</c>). The response carries counts per UTC week only:
/// no member ids, names or content, and small counts are withheld.
/// </summary>
[ApiController]
[Route("api/v1/metrics")]
[Produces("application/json")]
public sealed class MetricsController(CommunityMetricsService metrics) : ControllerBase
{
    [HttpGet("community")]
    [Authorize(Policy = Permissions.MetricsView)]
    [ProducesResponseType<CommunityReport>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<CommunityReport>> Community([FromQuery] int? weeks, CancellationToken cancellationToken)
    {
        var wanted = weeks ?? CommunityMetrics.DefaultWeeks;
        if (wanted is < CommunityMetrics.MinWeeks or > CommunityMetrics.MaxWeeks)
        {
            return UnprocessableEntity(ApiErrors.For(
                HttpContext,
                "metrics.weeks_invalid",
                $"Ask for {CommunityMetrics.MinWeeks} to {CommunityMetrics.MaxWeeks} weeks."));
        }

        return Ok(await metrics.ReportAsync(wanted, cancellationToken));
    }
}
