using System.ComponentModel.DataAnnotations;
using CircleShift.Api.Authorization;
using CircleShift.Api.Errors;
using CircleShift.Domain.Moderation;
using CircleShift.Infrastructure.Moderation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CircleShift.Api.Controllers;

/// <summary>
/// Reports, the moderator queue, decisions and appeals. Any signed-in member
/// can report what they can see and appeal decisions about themselves;
/// reviewing needs <c>moderation.review</c> and deciding appeals
/// <c>moderation.appeals</c>. Suggested labels are advice only: every outcome
/// is chosen by a moderator with a reason code.
/// </summary>
[ApiController]
[Route("api/v1")]
[Produces("application/json")]
public sealed class ModerationController(ModerationService moderation) : ControllerBase
{
    /// <summary>The policy version and the reasons members can report with.</summary>
    [HttpGet("moderation/policy")]
    [AllowAnonymous]
    public ActionResult<PolicyResponse> Policy() =>
        Ok(new PolicyResponse(ModerationPolicy.CurrentVersion, ModerationPolicy.ReportReasons, ModerationPolicy.NoViolation));

    /// <summary>Reports a post, message or profile. 201 for a new report, 200 when the caller already reported it.</summary>
    [HttpPost("reports")]
    [ProducesResponseType<ReportResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ReportResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiError>(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<ReportResponse>> Report(ReportRequest request, CancellationToken cancellationToken)
    {
        if (!ModerationNames.TryParseTarget(request.TargetKind, out var kind))
        {
            return Invalid("report.target_kind_invalid", "Report a post, message or profile.");
        }

        var result = await moderation.ReportAsync(User.RequireMemberId(), kind, request.TargetId, request.Reason, request.Note, cancellationToken);
        var body = new ReportResponse(result.ReportId, result.Created);
        return result.Created ? StatusCode(StatusCodes.Status201Created, body) : Ok(body);
    }

    [HttpGet("moderation/cases")]
    [Authorize(Policy = Permissions.ModerationReview)]
    public async Task<ActionResult<CasePageResponse>> Queue(
        [FromQuery] string? status,
        [FromQuery] int? limit,
        [FromQuery] int? offset,
        CancellationToken cancellationToken)
    {
        var wanted = CaseStatus.Open;
        if (!string.IsNullOrWhiteSpace(status) && !ModerationNames.TryParseStatus(status, out wanted))
        {
            return Invalid("moderation.status_invalid", "Filter by open, decided, appealed or closed.");
        }

        var page = await moderation.ListCasesAsync(User.RequireMemberId(), wanted, limit, offset, cancellationToken);
        return Ok(new CasePageResponse(
            [.. page.Items.Select(CaseSummaryResponse.From)],
            page.Counts.ToDictionary(count => count.Key.ToName(), count => count.Value),
            page.Limit,
            page.Offset));
    }

    [HttpGet("moderation/cases/{caseId:guid}")]
    [Authorize(Policy = Permissions.ModerationReview)]
    public async Task<ActionResult<CaseDetailResponse>> Case(Guid caseId, CancellationToken cancellationToken) =>
        Ok(CaseDetailResponse.From(await moderation.GetCaseAsync(User.RequireMemberId(), caseId, cancellationToken)));

    [HttpPost("moderation/cases/{caseId:guid}/decision")]
    [Authorize(Policy = Permissions.ModerationReview)]
    [ProducesResponseType<CaseDetailResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ApiError>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<CaseDetailResponse>> Decide(Guid caseId, DecisionRequest request, CancellationToken cancellationToken)
    {
        if (!ModerationNames.TryParseDisposition(request.Disposition, out var disposition))
        {
            return Invalid("moderation.disposition_invalid", "Choose no action, warning or content hidden.");
        }

        return Ok(CaseDetailResponse.From(await moderation.DecideAsync(
            User.RequireMemberId(),
            caseId,
            request.Version,
            disposition,
            request.Reason,
            request.Note,
            cancellationToken)));
    }

    [HttpPost("moderation/cases/{caseId:guid}/appeal/decision")]
    [Authorize(Policy = Permissions.ModerationAppeals)]
    [ProducesResponseType<CaseDetailResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ApiError>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<CaseDetailResponse>> DecideAppeal(Guid caseId, AppealDecisionRequest request, CancellationToken cancellationToken)
    {
        if (request.Outcome is not ("upheld" or "overturned"))
        {
            return Invalid("appeal.outcome_invalid", "Uphold or overturn the decision.");
        }

        return Ok(CaseDetailResponse.From(await moderation.DecideAppealAsync(
            User.RequireMemberId(),
            caseId,
            request.Outcome == "overturned",
            request.Note,
            cancellationToken)));
    }

    /// <summary>Decisions about the caller's posts, messages or profile.</summary>
    [HttpGet("members/me/moderation-decisions")]
    public async Task<ActionResult<IReadOnlyList<MemberDecisionResponse>>> MyDecisions(CancellationToken cancellationToken) =>
        Ok((await moderation.ListDecisionsAboutAsync(User.RequireMemberId(), cancellationToken)).Select(MemberDecisionResponse.From).ToList());

    [HttpPost("members/me/moderation-decisions/{caseId:guid}/appeal")]
    [ProducesResponseType<MemberDecisionResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ApiError>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<MemberDecisionResponse>> Appeal(Guid caseId, AppealRequest request, CancellationToken cancellationToken) =>
        StatusCode(
            StatusCodes.Status201Created,
            MemberDecisionResponse.From(await moderation.AppealAsync(User.RequireMemberId(), caseId, request.Statement, cancellationToken)));

    private UnprocessableEntityObjectResult Invalid(string code, string message) =>
        UnprocessableEntity(ApiErrors.For(HttpContext, code, message));
}

public sealed record PolicyResponse(string Version, IReadOnlyList<string> ReportReasons, string NoViolationReason);

public sealed record ReportRequest([Required] string TargetKind, Guid TargetId, [Required] string Reason, string? Note);

public sealed record ReportResponse(Guid Id, bool Created);

public sealed record DecisionRequest([Required] string Disposition, [Required] string Reason, string? Note, [Range(1, int.MaxValue)] int Version);

public sealed record AppealRequest([Required] string Statement);

public sealed record AppealDecisionRequest([Required] string Outcome, string? Note);

public sealed record CaseSummaryResponse(
    Guid Id,
    string TargetKind,
    Guid TargetId,
    Guid SubjectId,
    string SubjectName,
    string Status,
    int ReportCount,
    IReadOnlyList<string> SuggestedLabels,
    string Excerpt,
    DateTimeOffset OpenedAt,
    DateTimeOffset UpdatedAt,
    string? Disposition)
{
    public const int ExcerptLength = 160;

    public static CaseSummaryResponse From(CaseSummary summary) => new(
        summary.Case.Id,
        summary.Case.TargetKind.ToName(),
        summary.Case.TargetId,
        summary.Case.SubjectId,
        summary.SubjectName,
        summary.Case.Status.ToName(),
        summary.Case.ReportCount,
        summary.SuggestedLabels,
        Shorten(summary.Case.Evidence),
        summary.Case.OpenedAt,
        summary.Case.UpdatedAt,
        summary.Case.Disposition?.ToName());

    private static string Shorten(string evidence)
    {
        if (evidence.Length <= ExcerptLength)
        {
            return evidence;
        }

        var cut = char.IsHighSurrogate(evidence[ExcerptLength - 1]) ? ExcerptLength - 1 : ExcerptLength;
        return evidence[..cut] + "…";
    }
}

public sealed record CasePageResponse(IReadOnlyList<CaseSummaryResponse> Items, IReadOnlyDictionary<string, int> Counts, int Limit, int Offset);

public sealed record CaseReportResponse(Guid Id, Guid ReporterId, string ReporterName, string Reason, string? Note, string PolicyVersion, DateTimeOffset CreatedAt);

public sealed record SuggestionResponse(Guid Id, string Source, string Label, double? Confidence, int Start, int Length);

public sealed record DecisionResponse(
    string Disposition,
    string Reason,
    string? Note,
    Guid DecidedById,
    string? DecidedByName,
    DateTimeOffset DecidedAt,
    string PolicyVersion);

public sealed record AppealResponse(
    Guid Id,
    string Statement,
    string Status,
    DateTimeOffset CreatedAt,
    Guid? DecidedById,
    string? DecidedByName,
    DateTimeOffset? DecidedAt,
    string? Note);

public sealed record CaseDetailResponse(
    Guid Id,
    string TargetKind,
    Guid TargetId,
    Guid SubjectId,
    string SubjectName,
    string Status,
    int Version,
    string Evidence,
    string PolicyVersion,
    string ClassifierStatus,
    string? ClassifierModel,
    DateTimeOffset OpenedAt,
    IReadOnlyList<CaseReportResponse> Reports,
    IReadOnlyList<SuggestionResponse> Suggestions,
    DecisionResponse? Decision,
    AppealResponse? Appeal,
    bool CanDecide,
    bool CanDecideAppeal)
{
    public static CaseDetailResponse From(CaseDetail detail)
    {
        var found = detail.Case;
        return new CaseDetailResponse(
            found.Id,
            found.TargetKind.ToName(),
            found.TargetId,
            found.SubjectId,
            detail.SubjectName,
            found.Status.ToName(),
            found.Version,
            found.Evidence,
            found.PolicyVersion,
            found.ClassifierStatus,
            found.ClassifierModel,
            found.OpenedAt,
            [.. detail.Reports.Select(item => new CaseReportResponse(
                item.Report.Id,
                item.Report.ReporterId,
                item.ReporterName,
                item.Report.Reason,
                item.Report.Note,
                item.Report.PolicyVersion,
                item.Report.CreatedAt))],
            [.. detail.Suggestions.Select(suggestion => new SuggestionResponse(
                suggestion.Id,
                suggestion.Source,
                suggestion.Label,
                suggestion.Confidence,
                suggestion.Start,
                suggestion.Length))],
            found.DecidedAt is { } decidedAt
                ? new DecisionResponse(
                    found.Disposition!.Value.ToName(),
                    found.DecisionReason!,
                    found.DecisionNote,
                    found.DecidedById!.Value,
                    detail.DecidedByName,
                    decidedAt,
                    found.DecisionPolicyVersion!)
                : null,
            detail.Appeal is { } appeal ? AppealResponseFrom(appeal, detail.AppealDecidedByName) : null,
            detail.CanDecide,
            detail.CanDecideAppeal);
    }

    internal static AppealResponse AppealResponseFrom(ModerationAppeal appeal, string? decidedByName) => new(
        appeal.Id,
        appeal.Statement,
        appeal.Status.ToName(),
        appeal.CreatedAt,
        appeal.DecidedById,
        decidedByName,
        appeal.DecidedAt,
        appeal.DecisionNote);
}

/// <summary>A decision as the affected member sees it; who reported and who decided stay private.</summary>
public sealed record MemberDecisionResponse(
    Guid CaseId,
    string TargetKind,
    Guid TargetId,
    string Evidence,
    string Status,
    string Disposition,
    string Reason,
    string? Note,
    DateTimeOffset DecidedAt,
    string PolicyVersion,
    bool CanAppeal,
    MemberAppealResponse? Appeal)
{
    public static MemberDecisionResponse From(MemberDecision decision) => new(
        decision.CaseId,
        decision.TargetKind.ToName(),
        decision.TargetId,
        decision.Evidence,
        decision.Status.ToName(),
        decision.Disposition.ToName(),
        decision.Reason,
        decision.Note,
        decision.DecidedAt,
        decision.PolicyVersion,
        decision.CanAppeal,
        decision.Appeal is { } appeal
            ? new MemberAppealResponse(appeal.Statement, appeal.Status.ToName(), appeal.CreatedAt, appeal.DecidedAt, appeal.DecisionNote)
            : null);
}

public sealed record MemberAppealResponse(string Statement, string Status, DateTimeOffset CreatedAt, DateTimeOffset? DecidedAt, string? Note);
