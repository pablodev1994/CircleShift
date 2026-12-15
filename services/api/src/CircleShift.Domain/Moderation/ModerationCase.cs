namespace CircleShift.Domain.Moderation;

/// <summary>
/// Everything moderators need to decide about one reported post, message or
/// profile: a sanitized copy of the content as it was when first reported
/// (the evidence), the reports, the suggested labels and — once a moderator
/// acts — the decision with its reason code and policy version. At most one
/// case per target is open at a time; reports on a target that was already
/// decided open a new case. Every change bumps <see cref="Version"/>.
/// </summary>
public sealed class ModerationCase
{
    public const int NoteMaxLength = 1000;

    private ModerationCase()
    {
    }

    public Guid Id { get; private set; }

    public ModerationTargetKind TargetKind { get; private set; }

    public Guid TargetId { get; private set; }

    /// <summary>The member whose content (or profile) was reported.</summary>
    public Guid SubjectId { get; private set; }

    public CaseStatus Status { get; private set; }

    /// <summary>Sanitized content at the time of the first report (<see cref="ModerationText"/>).</summary>
    public string Evidence { get; private set; } = string.Empty;

    /// <summary>The community-rules version the case was opened under.</summary>
    public string PolicyVersion { get; private set; } = string.Empty;

    public int ReportCount { get; private set; }

    /// <summary>
    /// What the suggestion model did when the case opened: <c>ok</c>,
    /// <c>unavailable</c> (it failed; rule suggestions only) or <c>off</c>.
    /// </summary>
    public string ClassifierStatus { get; private set; } = string.Empty;

    public string? ClassifierModel { get; private set; }

    public int Version { get; private set; }

    public DateTimeOffset OpenedAt { get; private set; }

    public DateTimeOffset LastReportedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public Disposition? Disposition { get; private set; }

    /// <summary>A report reason, or <see cref="ModerationPolicy.NoViolation"/> with no action.</summary>
    public string? DecisionReason { get; private set; }

    public string? DecisionNote { get; private set; }

    public Guid? DecidedById { get; private set; }

    public DateTimeOffset? DecidedAt { get; private set; }

    public string? DecisionPolicyVersion { get; private set; }

    public static ModerationCase Open(
        Guid id,
        ModerationTargetKind kind,
        Guid targetId,
        Guid subjectId,
        string evidence,
        string classifierStatus,
        string? classifierModel,
        DateTimeOffset now)
    {
        if (id == Guid.Empty || targetId == Guid.Empty || subjectId == Guid.Empty)
        {
            throw new ArgumentException("A case needs ids for itself, its target and its subject.");
        }

        if (classifierStatus is not ("ok" or "unavailable" or "off"))
        {
            throw new ArgumentException("Unknown classifier status.", nameof(classifierStatus));
        }

        var at = now.ToUniversalTime();
        return new ModerationCase
        {
            Id = id,
            TargetKind = kind,
            TargetId = targetId,
            SubjectId = subjectId,
            Status = CaseStatus.Open,
            Evidence = ModerationText.Sanitize(evidence),
            PolicyVersion = ModerationPolicy.CurrentVersion,
            ClassifierStatus = classifierStatus,
            ClassifierModel = classifierModel,
            Version = 1,
            OpenedAt = at,
            LastReportedAt = at,
            UpdatedAt = at,
        };
    }

    /// <summary>Counts a new report on an open case.</summary>
    public void AddReport(DateTimeOffset now)
    {
        if (Status != CaseStatus.Open)
        {
            throw new InvalidOperationException("Reports only join open cases.");
        }

        ReportCount++;
        LastReportedAt = now.ToUniversalTime();
        UpdatedAt = LastReportedAt;
        Version++;
    }

    /// <summary>
    /// Records a moderator's decision. No action needs the reason
    /// <see cref="ModerationPolicy.NoViolation"/>; other outcomes cite a policy
    /// reason, and <c>other</c> needs a note explaining it.
    /// </summary>
    public void Decide(Guid moderatorId, int expectedVersion, Disposition disposition, string? reason, string? note, DateTimeOffset now)
    {
        CheckVersion(expectedVersion);
        if (Status != CaseStatus.Open)
        {
            throw new DomainException("moderation.already_decided", "This case has already been decided.");
        }

        if (moderatorId == SubjectId)
        {
            throw new DomainException("moderation.conflict_of_interest", "Moderators cannot decide cases about themselves.");
        }

        if (!Enum.IsDefined(disposition))
        {
            throw new DomainException("moderation.disposition_invalid", "Choose no action, warning or content hidden.");
        }

        reason = reason?.Trim();
        if (disposition == Moderation.Disposition.NoAction)
        {
            if (reason != ModerationPolicy.NoViolation)
            {
                throw new DomainException("moderation.reason_invalid", $"No action is recorded with the reason {ModerationPolicy.NoViolation}.");
            }
        }
        else if (!ModerationPolicy.IsReportReason(reason))
        {
            throw new DomainException("moderation.reason_invalid", "Cite the community rule that was broken.");
        }

        note = Normalize(note);
        if (reason == "other" && note is null)
        {
            throw new DomainException("moderation.note_required", "Explain decisions made for another reason.");
        }

        if (disposition == Moderation.Disposition.ContentHidden && TargetKind != ModerationTargetKind.Post)
        {
            throw new DomainException("moderation.disposition_invalid", "Only posts can be hidden for now; give a warning instead.");
        }

        var at = now.ToUniversalTime();
        Status = CaseStatus.Decided;
        Disposition = disposition;
        DecisionReason = reason;
        DecisionNote = note;
        DecidedById = moderatorId;
        DecidedAt = at;
        DecisionPolicyVersion = ModerationPolicy.CurrentVersion;
        UpdatedAt = at;
        Version++;
    }

    public void MarkAppealed(DateTimeOffset now)
    {
        if (Status != CaseStatus.Decided || Disposition is null or Moderation.Disposition.NoAction)
        {
            throw new DomainException("appeal.not_appealable", "Only decisions that took action can be appealed.");
        }

        Status = CaseStatus.Appealed;
        UpdatedAt = now.ToUniversalTime();
        Version++;
    }

    public void Close(DateTimeOffset now)
    {
        if (Status != CaseStatus.Appealed)
        {
            throw new InvalidOperationException("Only appealed cases are closed by an appeal decision.");
        }

        Status = CaseStatus.Closed;
        UpdatedAt = now.ToUniversalTime();
        Version++;
    }

    internal static string? Normalize(string? note)
    {
        var trimmed = note?.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        if (trimmed.Length > NoteMaxLength)
        {
            throw new DomainException("moderation.note_length", $"Notes can be up to {NoteMaxLength} characters.");
        }

        if (trimmed.Any(character => char.IsControl(character) && character != '\n'))
        {
            throw new DomainException("moderation.note_invalid", "Notes cannot contain control characters.");
        }

        return trimmed;
    }

    private void CheckVersion(int expectedVersion)
    {
        if (expectedVersion != Version)
        {
            throw new DomainException("moderation.stale_version", "This case changed since you loaded it. Reload and try again.");
        }
    }
}
