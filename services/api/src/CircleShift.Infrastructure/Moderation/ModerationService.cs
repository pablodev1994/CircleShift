using CircleShift.Application.Abstractions;
using CircleShift.Domain;
using CircleShift.Domain.Moderation;
using CircleShift.Domain.Posts;
using CircleShift.Infrastructure.Embeddings;
using CircleShift.Infrastructure.Persistence;
using CircleShift.Infrastructure.Posts;
using CircleShift.Infrastructure.Profiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CircleShift.Infrastructure.Moderation;

/// <summary>
/// Reports, moderation cases and appeals. Members report what they can see;
/// the first report on a target opens a case with a sanitized copy of the
/// content and suggested labels (deterministic rules plus the suggestion
/// model). Only people decide: a moderator records an outcome with a reason
/// code under the current policy version, the affected member may appeal once,
/// and a different moderator reviews the appeal. Moderators never see cases
/// about themselves and cannot decide cases they reported.
/// </summary>
public sealed class ModerationService(
    CircleShiftDbContext db,
    PostService posts,
    ProfileService profiles,
    IModerationClassifier classifier,
    ModerationOptions options,
    IClock clock,
    ILogger<ModerationService> logger)
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 50;
    public const int MaxSuggestionsPerSource = 20;

    private const int MaxAttempts = 4;

    public async Task<ReportResult> ReportAsync(
        Guid reporterId,
        ModerationTargetKind kind,
        Guid targetId,
        string? reason,
        string? note,
        CancellationToken cancellationToken = default)
    {
        var target = await FindTargetAsync(reporterId, kind, targetId, cancellationToken)
            ?? throw new DomainException("report.target_not_found", "Nothing to report with this id.");
        if (target.SubjectId == reporterId)
        {
            throw new DomainException("report.self", "You cannot report your own content.");
        }

        // Validates reason and note before anything is stored.
        _ = ModerationReport.File(Guid.NewGuid(), Guid.NewGuid(), reporterId, reason, note, clock.UtcNow);

        // The suggestion model runs before any lock is taken, and only when this report is likely to open the case.
        var evidence = ModerationText.Sanitize(target.Content);
        var caseIsOpen = await db.ModerationCases.AnyAsync(
            @case => @case.TargetKind == target.Kind && @case.TargetId == target.Id && @case.Status == CaseStatus.Open,
            cancellationToken);
        (string Status, string? Model, IReadOnlyList<SuggestedLabel> Labels)? classification = caseIsOpen ? null : await ClassifyAsync(evidence, cancellationToken);

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var strategy = db.Database.CreateExecutionStrategy();
                return await strategy.ExecuteAsync(async () =>
                {
                    db.ChangeTracker.Clear();
                    await using var transaction = db.Database.IsRelational()
                        ? await db.Database.BeginTransactionAsync(cancellationToken)
                        : null;
                    if (transaction is not null)
                    {
                        // Reports on one target take turns, so they open one case and count every report.
                        var key = $"moderation:{target.Kind.ToName()}:{target.Id}";
                        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", cancellationToken);
                    }

                    var result = await TryReportAsync(reporterId, target, evidence, classification, reason, note, cancellationToken);
                    if (transaction is not null)
                    {
                        await transaction.CommitAsync(cancellationToken);
                    }

                    return result;
                });
            }
            catch (DbUpdateException error) when (attempt < MaxAttempts && (error is DbUpdateConcurrencyException || IsUniqueViolation(error)))
            {
                // A parallel report opened the case or joined it first: look again.
                db.ChangeTracker.Clear();
            }
        }
    }

    /// <summary>The queue: open cases oldest first, other statuses most recently changed first.</summary>
    public async Task<CasePage> ListCasesAsync(Guid moderatorId, CaseStatus status, int? limit, int? offset, CancellationToken cancellationToken = default)
    {
        var (take, skip) = Paging(limit, offset);
        var visible = db.ModerationCases.AsNoTracking().Where(@case => @case.SubjectId != moderatorId);
        var counts = await visible
            .GroupBy(@case => @case.Status)
            .Select(group => new { group.Key, Count = group.Count() })
            .ToListAsync(cancellationToken);

        var filtered = visible.Where(@case => @case.Status == status);
        filtered = status == CaseStatus.Open
            ? filtered.OrderBy(@case => @case.OpenedAt).ThenBy(@case => @case.Id)
            : filtered.OrderByDescending(@case => @case.UpdatedAt).ThenByDescending(@case => @case.Id);
        var cases = await filtered.Skip(skip).Take(take).ToListAsync(cancellationToken);

        var caseIds = cases.Select(@case => @case.Id).ToList();
        var labels = await db.ModerationSuggestions.AsNoTracking()
            .Where(suggestion => caseIds.Contains(suggestion.CaseId))
            .Select(suggestion => new { suggestion.CaseId, suggestion.Label })
            .ToListAsync(cancellationToken);
        var names = await NamesAsync(cases.Select(@case => @case.SubjectId), cancellationToken);

        var items = cases.Select(@case => new CaseSummary(
            @case,
            names.GetValueOrDefault(@case.SubjectId, string.Empty),
            [.. labels.Where(label => label.CaseId == @case.Id).Select(label => label.Label).Distinct().Order(StringComparer.Ordinal)]))
            .ToList();
        var byStatus = Enum.GetValues<CaseStatus>().ToDictionary(
            value => value,
            value => counts.SingleOrDefault(count => count.Key == value)?.Count ?? 0);
        return new CasePage(items, byStatus, take, skip);
    }

    public async Task<CaseDetail> GetCaseAsync(Guid moderatorId, Guid caseId, CancellationToken cancellationToken = default)
    {
        var found = await db.ModerationCases.AsNoTracking()
            .SingleOrDefaultAsync(@case => @case.Id == caseId && @case.SubjectId != moderatorId, cancellationToken)
            ?? throw CaseNotFound();
        return await DetailAsync(moderatorId, found, cancellationToken);
    }

    public async Task<CaseDetail> DecideAsync(
        Guid moderatorId,
        Guid caseId,
        int expectedVersion,
        Disposition disposition,
        string? reason,
        string? note,
        CancellationToken cancellationToken = default)
    {
        var found = await db.ModerationCases.SingleOrDefaultAsync(@case => @case.Id == caseId && @case.SubjectId != moderatorId, cancellationToken)
            ?? throw CaseNotFound();
        if (await db.ModerationReports.AnyAsync(report => report.CaseId == caseId && report.ReporterId == moderatorId, cancellationToken))
        {
            throw new DomainException("moderation.conflict_of_interest", "You reported this content; another moderator decides it.");
        }

        var now = clock.UtcNow;
        found.Decide(moderatorId, expectedVersion, disposition, reason, note, now);
        if (disposition == Disposition.ContentHidden
            && await db.Posts.SingleOrDefaultAsync(post => post.Id == found.TargetId, cancellationToken) is { } post
            && post.HideByModerator(now))
        {
            // The worker removes the hidden post's vectors.
            await EmbeddingOutbox.EnqueueAsync(db, post, now, cancellationToken);
        }

        await SaveAsync(cancellationToken);
        logger.LogInformation(
            "Moderator {ModeratorId} decided case {CaseId}: {Disposition} ({Reason})",
            moderatorId,
            caseId,
            disposition.ToName(),
            found.DecisionReason);
        return await DetailAsync(moderatorId, found, cancellationToken);
    }

    /// <summary>Decisions about the caller's content or profile; open cases stay private until decided.</summary>
    public async Task<IReadOnlyList<MemberDecision>> ListDecisionsAboutAsync(Guid memberId, CancellationToken cancellationToken = default)
    {
        var cases = await db.ModerationCases.AsNoTracking()
            .Where(@case => @case.SubjectId == memberId && @case.Status != CaseStatus.Open)
            .OrderByDescending(@case => @case.DecidedAt)
            .ThenByDescending(@case => @case.Id)
            .Take(MaxPageSize)
            .ToListAsync(cancellationToken);
        var caseIds = cases.Select(@case => @case.Id).ToList();
        var appeals = await db.ModerationAppeals.AsNoTracking()
            .Where(appeal => caseIds.Contains(appeal.CaseId))
            .ToDictionaryAsync(appeal => appeal.CaseId, cancellationToken);
        return [.. cases.Select(@case => MemberDecision.From(@case, appeals.GetValueOrDefault(@case.Id)))];
    }

    public async Task<MemberDecision> AppealAsync(Guid memberId, Guid caseId, string? statement, CancellationToken cancellationToken = default)
    {
        var found = await db.ModerationCases.SingleOrDefaultAsync(
                @case => @case.Id == caseId && @case.SubjectId == memberId && @case.Status != CaseStatus.Open,
                cancellationToken)
            ?? throw CaseNotFound();
        if (await db.ModerationAppeals.AnyAsync(appeal => appeal.CaseId == caseId, cancellationToken))
        {
            throw new DomainException("appeal.already_filed", "Each decision can be appealed once.");
        }

        var appeal = ModerationAppeal.File(Guid.CreateVersion7(clock.UtcNow), found, memberId, statement, clock.UtcNow);
        db.ModerationAppeals.Add(appeal);
        await SaveAsync(cancellationToken);
        logger.LogInformation("Member {MemberId} appealed case {CaseId}", memberId, caseId);
        return MemberDecision.From(found, appeal);
    }

    public async Task<CaseDetail> DecideAppealAsync(
        Guid moderatorId,
        Guid caseId,
        bool overturn,
        string? note,
        CancellationToken cancellationToken = default)
    {
        var found = await db.ModerationCases.SingleOrDefaultAsync(@case => @case.Id == caseId && @case.SubjectId != moderatorId, cancellationToken)
            ?? throw CaseNotFound();
        var appeal = await db.ModerationAppeals.SingleOrDefaultAsync(candidate => candidate.CaseId == caseId, cancellationToken)
            ?? throw new DomainException("appeal.not_found", "This case has no appeal.");

        var now = clock.UtcNow;
        appeal.Decide(found, moderatorId, overturn, note, now);
        if (overturn
            && found.Disposition == Disposition.ContentHidden
            && await db.Posts.SingleOrDefaultAsync(post => post.Id == found.TargetId, cancellationToken) is { } post
            && post.RestoreByModerator(now))
        {
            await EmbeddingOutbox.EnqueueAsync(db, post, now, cancellationToken);
        }

        await SaveAsync(cancellationToken);
        logger.LogInformation("Moderator {ModeratorId} {Outcome} the appeal on case {CaseId}", moderatorId, appeal.Status.ToName(), caseId);
        return await DetailAsync(moderatorId, found, cancellationToken);
    }

    private async Task<ReportResult> TryReportAsync(
        Guid reporterId,
        ReportTarget target,
        string evidence,
        (string Status, string? Model, IReadOnlyList<SuggestedLabel> Labels)? classification,
        string? reason,
        string? note,
        CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var open = await db.ModerationCases.SingleOrDefaultAsync(
            @case => @case.TargetKind == target.Kind && @case.TargetId == target.Id && @case.Status == CaseStatus.Open,
            cancellationToken);

        if (open is not null
            && await db.ModerationReports.AsNoTracking().SingleOrDefaultAsync(
                report => report.CaseId == open.Id && report.ReporterId == reporterId,
                cancellationToken) is { } existing)
        {
            return new ReportResult(open.Id, existing.Id, false);
        }

        if (open is null
            && await RepeatAfterDecisionAsync(reporterId, target, evidence, cancellationToken) is { } repeat)
        {
            // A moderator already decided this exact content on this member's report: the decision stands
            // (an override of the suggestions included) until the content changes or someone else reports it.
            return repeat;
        }

        var since = now.AddDays(-1);
        if (await db.ModerationReports.CountAsync(report => report.ReporterId == reporterId && report.CreatedAt > since, cancellationToken)
            >= options.DailyReportLimit)
        {
            throw new DomainException("report.limit_reached", "You have sent many reports today. Moderators will look at them; try again tomorrow.");
        }

        if (open is null)
        {
            // The case was decided after the first look: ask the model now (rare).
            classification ??= await ClassifyAsync(evidence, cancellationToken);
            open = OpenCase(target, evidence, classification.Value, now);
        }

        var report = ModerationReport.File(Guid.CreateVersion7(now), open.Id, reporterId, reason, note, now);
        open.AddReport(now);
        db.ModerationReports.Add(report);
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Member {ReporterId} reported {TargetKind} {TargetId} (case {CaseId})", reporterId, target.Kind.ToName(), target.Id, open.Id);
        return new ReportResult(open.Id, report.Id, true);
    }

    private async Task<ReportResult?> RepeatAfterDecisionAsync(Guid reporterId, ReportTarget target, string evidence, CancellationToken cancellationToken)
    {
        var earlier = await db.ModerationReports.AsNoTracking()
            .Where(report => report.ReporterId == reporterId)
            .Join(
                db.ModerationCases.AsNoTracking().Where(@case => @case.TargetKind == target.Kind
                    && @case.TargetId == target.Id
                    && @case.Status != CaseStatus.Open
                    && @case.Evidence == evidence),
                report => report.CaseId,
                @case => @case.Id,
                (report, @case) => new { report.Id, report.CaseId, @case.DecidedAt })
            .OrderByDescending(match => match.DecidedAt)
            .ThenByDescending(match => match.Id)
            .FirstOrDefaultAsync(cancellationToken);
        return earlier is null ? null : new ReportResult(earlier.CaseId, earlier.Id, false);
    }

    private ModerationCase OpenCase(
        ReportTarget target,
        string evidence,
        (string Status, string? Model, IReadOnlyList<SuggestedLabel> Labels) classification,
        DateTimeOffset now)
    {
        var (status, model, suggested) = classification;
        var opened = ModerationCase.Open(Guid.CreateVersion7(now), target.Kind, target.Id, target.SubjectId, evidence, status, model, now);
        db.ModerationCases.Add(opened);
        db.ModerationSuggestions.AddRange(ModerationRules.Check(opened.Evidence)
            .Take(MaxSuggestionsPerSource)
            .Select(label => ModerationSuggestion.From(Guid.NewGuid(), opened.Id, ModerationRules.Version, label)));
        db.ModerationSuggestions.AddRange(suggested.Select(label => ModerationSuggestion.From(Guid.NewGuid(), opened.Id, model!, label)));
        return opened;
    }

    /// <summary>
    /// Asks the suggestion model, keeping only labels the policy knows whose
    /// spans lie inside the evidence. A slow or failing model never blocks a
    /// report: the case opens with rule suggestions only.
    /// </summary>
    private async Task<(string Status, string? Model, IReadOnlyList<SuggestedLabel> Labels)> ClassifyAsync(string evidence, CancellationToken cancellationToken)
    {
        if (classifier is NoModerationClassifier)
        {
            return ("off", null, []);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(options.ClassifierTimeoutSeconds));
        try
        {
            var raw = await classifier.ClassifyAsync(evidence, timeout.Token)
                ?? throw new ModerationUnavailableException("invalid_output", "The model returned no label list.");
            var labels = raw
                .Select(label => new SuggestedLabel(label.Label, label.Confidence, label.Start, label.Length))
                .Where(label => label.IsValidFor(evidence))
                .DistinctBy(label => (label.Label, label.Start, label.Length))
                .Take(MaxSuggestionsPerSource)
                .ToList();
            if (labels.Count < raw.Count)
            {
                logger.LogWarning("Moderation model {Model} returned {Dropped} invalid or repeated labels", classifier.ModelVersion, raw.Count - labels.Count);
            }

            return ("ok", classifier.ModelVersion, labels);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            // Any failure of the model (an outage, a timeout, a crash in its client) leaves the report to people.
            // Only a code or the exception type is logged, never its message: it may quote the evidence.
            var code = error switch
            {
                ModerationUnavailableException unavailable => unavailable.Code,
                OperationCanceledException => "timeout",
                _ => error.GetType().Name,
            };
            logger.LogWarning("Moderation model {Model} unavailable ({Code}); case opens with rule suggestions only", classifier.ModelVersion, code);
            return ("unavailable", classifier.ModelVersion, []);
        }
    }

    private async Task<ReportTarget?> FindTargetAsync(Guid reporterId, ModerationTargetKind kind, Guid targetId, CancellationToken cancellationToken)
    {
        switch (kind)
        {
            case ModerationTargetKind.Post:
                if (await posts.FindAsync(reporterId, targetId, cancellationToken) is not { Status: PostStatus.Published } view)
                {
                    return null;
                }

                return new ReportTarget(kind, targetId, view.Author.Id, $"{view.Title}\n\n{view.Body}");
            case ModerationTargetKind.Profile:
                return await profiles.FindVisibleAsync(reporterId, targetId, cancellationToken) is { } member
                    ? new ReportTarget(kind, targetId, member.Id, $"{member.DisplayName}\n\n{member.Bio}")
                    : null;
            case ModerationTargetKind.Message:
                var message = await db.Messages.AsNoTracking()
                    .Where(candidate => candidate.Id == targetId
                        && db.ConversationMembers.Any(seat => seat.ConversationId == candidate.ConversationId && seat.MemberId == reporterId))
                    .Select(candidate => new { candidate.SenderId, candidate.Body })
                    .SingleOrDefaultAsync(cancellationToken);
                return message is null ? null : new ReportTarget(kind, targetId, message.SenderId, message.Body);
            default:
                return null;
        }
    }

    private async Task<CaseDetail> DetailAsync(Guid moderatorId, ModerationCase found, CancellationToken cancellationToken)
    {
        var reports = await db.ModerationReports.AsNoTracking()
            .Where(report => report.CaseId == found.Id)
            .OrderBy(report => report.CreatedAt)
            .ThenBy(report => report.Id)
            .ToListAsync(cancellationToken);
        var suggestions = await db.ModerationSuggestions.AsNoTracking()
            .Where(suggestion => suggestion.CaseId == found.Id)
            .OrderBy(suggestion => suggestion.Start)
            .ThenBy(suggestion => suggestion.Source)
            .ThenBy(suggestion => suggestion.Label)
            .ToListAsync(cancellationToken);
        var appeal = await db.ModerationAppeals.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.CaseId == found.Id, cancellationToken);
        var names = await NamesAsync(
            [found.SubjectId, .. reports.Select(report => report.ReporterId), .. new[] { found.DecidedById, appeal?.DecidedById }.OfType<Guid>()],
            cancellationToken);

        var reported = reports.Any(report => report.ReporterId == moderatorId);
        return new CaseDetail(
            found,
            names.GetValueOrDefault(found.SubjectId, string.Empty),
            [.. reports.Select(report => new CaseReport(report, names.GetValueOrDefault(report.ReporterId, string.Empty)))],
            suggestions,
            appeal,
            found.DecidedById is { } decider ? names.GetValueOrDefault(decider) : null,
            appeal?.DecidedById is { } reviewer ? names.GetValueOrDefault(reviewer) : null,
            CanDecide: found.Status == CaseStatus.Open && !reported,
            CanDecideAppeal: appeal is { Status: AppealStatus.Pending } && found.DecidedById != moderatorId);
    }

    private async Task<Dictionary<Guid, string>> NamesAsync(IEnumerable<Guid> memberIds, CancellationToken cancellationToken)
    {
        var ids = memberIds.Distinct().ToList();
        return await db.Members.AsNoTracking()
            .Where(member => ids.Contains(member.Id))
            .ToDictionaryAsync(member => member.Id, member => member.DisplayName, cancellationToken);
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new DomainException("moderation.stale_version", "This case changed since you loaded it. Reload and try again.");
        }
        catch (DbUpdateException error) when (IsUniqueViolation(error))
        {
            throw new DomainException("appeal.already_filed", "Each decision can be appealed once.");
        }
    }

    private static (int Take, int Skip) Paging(int? limit, int? offset)
    {
        var take = limit ?? DefaultPageSize;
        var skip = offset ?? 0;
        if (take is < 1 or > MaxPageSize || skip < 0)
        {
            throw new DomainException("moderation.paging_invalid", $"Use a limit of 1-{MaxPageSize} and an offset of 0 or more.");
        }

        return (take, skip);
    }

    private static bool IsUniqueViolation(DbUpdateException error) =>
        error.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation };

    private static DomainException CaseNotFound() => new("moderation.case_not_found", "No case with this id.");

    private sealed record ReportTarget(ModerationTargetKind Kind, Guid Id, Guid SubjectId, string Content);
}

public sealed record ReportResult(Guid CaseId, Guid ReportId, bool Created);

public sealed record CaseSummary(ModerationCase Case, string SubjectName, IReadOnlyList<string> SuggestedLabels);

public sealed record CasePage(IReadOnlyList<CaseSummary> Items, IReadOnlyDictionary<CaseStatus, int> Counts, int Limit, int Offset);

public sealed record CaseReport(ModerationReport Report, string ReporterName);

public sealed record CaseDetail(
    ModerationCase Case,
    string SubjectName,
    IReadOnlyList<CaseReport> Reports,
    IReadOnlyList<ModerationSuggestion> Suggestions,
    ModerationAppeal? Appeal,
    string? DecidedByName,
    string? AppealDecidedByName,
    bool CanDecide,
    bool CanDecideAppeal);

/// <summary>A decision as the affected member sees it: no reporters, no suggestions, no moderator names.</summary>
public sealed record MemberDecision(
    Guid CaseId,
    ModerationTargetKind TargetKind,
    Guid TargetId,
    string Evidence,
    CaseStatus Status,
    Disposition Disposition,
    string Reason,
    string? Note,
    DateTimeOffset DecidedAt,
    string PolicyVersion,
    ModerationAppeal? Appeal)
{
    public bool CanAppeal => Appeal is null && Status == CaseStatus.Decided && Disposition != Disposition.NoAction;

    public static MemberDecision From(ModerationCase decided, ModerationAppeal? appeal) => new(
        decided.Id,
        decided.TargetKind,
        decided.TargetId,
        decided.Evidence,
        decided.Status,
        decided.Disposition!.Value,
        decided.DecisionReason!,
        decided.DecisionNote,
        decided.DecidedAt!.Value,
        decided.DecisionPolicyVersion!,
        appeal);
}
