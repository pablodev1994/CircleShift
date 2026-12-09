using CircleShift.Api.Authorization;
using CircleShift.Api.Errors;
using CircleShift.Domain.Matching;
using CircleShift.Infrastructure.Matching;
using Microsoft.AspNetCore.Mvc;

namespace CircleShift.Api.Controllers;

/// <summary>
/// Ranked, explained matches for one of the caller's own published posts
/// (ADR 0003). Eligibility — post visibility, blocks in either direction and
/// shared languages — is applied before scoring; the score only orders the
/// members who passed. Anyone else's post id answers 404
/// <c>matches.post_not_found</c>.
/// </summary>
[ApiController]
[Route("api/v1/matches")]
[Produces("application/json")]
public sealed class MatchesController(MatchService matches) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<MatchesResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiError>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ApiError>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<MatchesResponse>> List([FromQuery] Guid? postId, [FromQuery] int? limit, CancellationToken cancellationToken)
    {
        if (postId is not { } id || id == Guid.Empty)
        {
            return UnprocessableEntity(ApiErrors.For(HttpContext, "matches.post_required", "Choose one of your published posts."));
        }

        var results = await matches.ForPostAsync(User.RequireMemberId(), id, limit, cancellationToken);
        return Ok(MatchesResponse.From(results));
    }
}

public sealed record MatchWeightsResponse(double Compatibility, double Reciprocal, double Availability);

public sealed record MatchReasonResponse(string Code, IReadOnlyList<string> Skills, IReadOnlyList<string> Keywords, IReadOnlyList<string> Languages)
{
    public static MatchReasonResponse From(MatchReason reason) =>
        new(reason.Code, reason.Skills ?? [], reason.Keywords ?? [], reason.Languages ?? []);
}

public sealed record MatchResponse(
    PostResponse Post,
    double Score,
    MatchWeightsResponse Components,
    IReadOnlyList<MatchReasonResponse> Reasons,
    string SimilaritySource);

public sealed record MatchesResponse(
    PostResponse Post,
    string ModelVersion,
    string EmbeddingModel,
    MatchWeightsResponse Weights,
    string Disclaimer,
    int Eligible,
    IReadOnlyList<MatchResponse> Items)
{
    public static MatchesResponse From(MatchResults results) => new(
        PostResponse.From(results.Post),
        results.ModelVersion,
        results.EmbeddingModel,
        new MatchWeightsResponse(MatchScore.CompatibilityWeight, MatchScore.ReciprocalWeight, MatchScore.AvailabilityWeight),
        MatchService.Disclaimer,
        results.Eligible,
        [.. results.Items.Select(match => new MatchResponse(
            PostResponse.From(match.Post),
            match.Score,
            new MatchWeightsResponse(match.Components.Compatibility, match.Components.Reciprocal, match.Components.Availability),
            [.. match.Reasons.Select(MatchReasonResponse.From)],
            match.SimilaritySource))]);
}
