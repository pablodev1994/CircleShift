namespace CircleShift.Domain.Moderation;

/// <summary>
/// One member's report about a target. A reporter reports a target once per
/// case; the reason is one of <see cref="ModerationPolicy.ReportReasons"/>.
/// Reports are never shown to the reported member.
/// </summary>
public sealed class ModerationReport
{
    public const int NoteMaxLength = 500;

    private ModerationReport()
    {
    }

    public Guid Id { get; private set; }

    public Guid CaseId { get; private set; }

    public Guid ReporterId { get; private set; }

    public string Reason { get; private set; } = string.Empty;

    public string? Note { get; private set; }

    public string PolicyVersion { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    public static ModerationReport File(Guid id, Guid caseId, Guid reporterId, string? reason, string? note, DateTimeOffset now)
    {
        reason = reason?.Trim().ToLowerInvariant();
        if (!ModerationPolicy.IsReportReason(reason))
        {
            throw new DomainException("report.reason_invalid", "Pick one of the listed reasons.");
        }

        var trimmed = note?.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        if (trimmed?.Length > NoteMaxLength)
        {
            throw new DomainException("report.note_length", $"Report notes can be up to {NoteMaxLength} characters.");
        }

        if (trimmed?.Any(character => char.IsControl(character) && character != '\n') == true)
        {
            throw new DomainException("report.note_invalid", "Report notes cannot contain control characters.");
        }

        if (reason == "other" && string.IsNullOrEmpty(trimmed))
        {
            throw new DomainException("report.note_required", "Tell moderators what is wrong when you pick other.");
        }

        return new ModerationReport
        {
            Id = id,
            CaseId = caseId,
            ReporterId = reporterId,
            Reason = reason!,
            Note = string.IsNullOrEmpty(trimmed) ? null : trimmed,
            PolicyVersion = ModerationPolicy.CurrentVersion,
            CreatedAt = now.ToUniversalTime(),
        };
    }
}

/// <summary>
/// A policy label suggested for a case by the deterministic rules or the
/// suggestion model, pointing at a span of the case's evidence. Suggestions
/// are advice for the moderator and never change anything by themselves.
/// </summary>
public sealed class ModerationSuggestion
{
    private ModerationSuggestion()
    {
    }

    public Guid Id { get; private set; }

    public Guid CaseId { get; private set; }

    /// <summary><see cref="ModerationRules.Version"/> or the model version.</summary>
    public string Source { get; private set; } = string.Empty;

    public string Label { get; private set; } = string.Empty;

    public double? Confidence { get; private set; }

    public int Start { get; private set; }

    public int Length { get; private set; }

    public static ModerationSuggestion From(Guid id, Guid caseId, string source, SuggestedLabel label) => new()
    {
        Id = id,
        CaseId = caseId,
        Source = source,
        Label = label.Label,
        Confidence = label.Confidence is { } confidence ? Math.Round(confidence, 3) : null,
        Start = label.Start,
        Length = label.Length,
    };
}

/// <summary>
/// The affected member's one appeal against a decision that took action. A
/// moderator other than the one who decided reviews it and either upholds or
/// overturns the decision.
/// </summary>
public sealed class ModerationAppeal
{
    public const int StatementMinLength = 10;
    public const int StatementMaxLength = 1000;

    private ModerationAppeal()
    {
    }

    public Guid Id { get; private set; }

    public Guid CaseId { get; private set; }

    public Guid AppellantId { get; private set; }

    public string Statement { get; private set; } = string.Empty;

    public AppealStatus Status { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public Guid? DecidedById { get; private set; }

    public DateTimeOffset? DecidedAt { get; private set; }

    public string? DecisionNote { get; private set; }

    public static ModerationAppeal File(Guid id, ModerationCase decided, Guid appellantId, string? statement, DateTimeOffset now)
    {
        if (appellantId != decided.SubjectId)
        {
            throw new DomainException("moderation.case_not_found", "No case with this id.");
        }

        var text = statement?.Replace("\r\n", "\n", StringComparison.Ordinal).Trim() ?? string.Empty;
        if (text.Length is < StatementMinLength or > StatementMaxLength)
        {
            throw new DomainException("appeal.statement_length", $"Explain your appeal in {StatementMinLength}-{StatementMaxLength} characters.");
        }

        if (text.Any(character => char.IsControl(character) && character != '\n'))
        {
            throw new DomainException("appeal.statement_invalid", "Appeals cannot contain control characters.");
        }

        decided.MarkAppealed(now);
        return new ModerationAppeal
        {
            Id = id,
            CaseId = decided.Id,
            AppellantId = appellantId,
            Statement = text,
            Status = AppealStatus.Pending,
            CreatedAt = now.ToUniversalTime(),
        };
    }

    /// <summary>Upholds or overturns the decision; the reviewer must not be the moderator who decided it.</summary>
    public void Decide(ModerationCase appealed, Guid moderatorId, bool overturn, string? note, DateTimeOffset now)
    {
        if (Status != AppealStatus.Pending)
        {
            throw new DomainException("appeal.already_decided", "This appeal has already been decided.");
        }

        if (moderatorId == appealed.DecidedById || moderatorId == appealed.SubjectId)
        {
            throw new DomainException("appeal.same_moderator", "A different moderator reviews appeals.");
        }

        var text = ModerationCase.Normalize(note)
            ?? throw new DomainException("appeal.note_required", "Explain the appeal decision to the member.");

        appealed.Close(now);
        Status = overturn ? AppealStatus.Overturned : AppealStatus.Upheld;
        DecidedById = moderatorId;
        DecidedAt = now.ToUniversalTime();
        DecisionNote = text;
    }
}
