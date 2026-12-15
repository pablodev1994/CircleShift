namespace CircleShift.Domain.Moderation;

/// <summary>
/// The moderation vocabulary of <c>docs/community-policy/community-rules.md</c>.
/// Every report, case and decision stores <see cref="CurrentVersion"/>, so a
/// decision can always be read against the rules that applied when it was made.
/// </summary>
public static class ModerationPolicy
{
    /// <summary>Bump when the community rules change what a reason or outcome means.</summary>
    public const string CurrentVersion = "community-rules.v1";

    /// <summary>The reason code a moderator gives with <see cref="Disposition.NoAction"/>.</summary>
    public const string NoViolation = "no_violation";

    /// <summary>Reasons a member can pick when reporting, and moderators cite when acting.</summary>
    public static IReadOnlyList<string> ReportReasons { get; } =
    [
        "harassment",
        "hate_speech",
        "sexual_content",
        "contact_sharing",
        "paid_service",
        "spam",
        "minor_safety",
        "other",
    ];

    /// <summary>Labels a suggestion may carry: the report reasons except <c>other</c>.</summary>
    public static IReadOnlyList<string> SuggestionLabels { get; } = [.. ReportReasons.Where(reason => reason != "other")];

    public static bool IsReportReason(string? value) => value is not null && ReportReasons.Contains(value, StringComparer.Ordinal);

    public static bool IsSuggestionLabel(string? value) => value is not null && SuggestionLabels.Contains(value, StringComparer.Ordinal);
}

/// <summary>What a report points at.</summary>
public enum ModerationTargetKind
{
    Post,
    Message,
    Profile,
}

/// <summary>
/// A moderator's outcome. There is deliberately no automatic ban: account
/// suspension is not available yet, and every outcome is chosen by a person.
/// </summary>
public enum Disposition
{
    NoAction,
    Warning,
    ContentHidden,
}

/// <summary>
/// <see cref="Open"/> (waiting for a moderator) → <see cref="Decided"/> →
/// <see cref="Appealed"/> (the affected member asked for a second look) →
/// <see cref="Closed"/>. A decided case that is never appealed stays decided.
/// </summary>
public enum CaseStatus
{
    Open,
    Decided,
    Appealed,
    Closed,
}

public enum AppealStatus
{
    Pending,
    Upheld,
    Overturned,
}

/// <summary>The lower-case names used in the API and the database.</summary>
public static class ModerationNames
{
    public static string ToName(this ModerationTargetKind kind) => kind switch
    {
        ModerationTargetKind.Post => "post",
        ModerationTargetKind.Message => "message",
        ModerationTargetKind.Profile => "profile",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown target kind."),
    };

    public static string ToName(this Disposition disposition) => disposition switch
    {
        Disposition.NoAction => "no_action",
        Disposition.Warning => "warning",
        Disposition.ContentHidden => "content_hidden",
        _ => throw new ArgumentOutOfRangeException(nameof(disposition), disposition, "Unknown disposition."),
    };

    public static string ToName(this CaseStatus status) => status switch
    {
        CaseStatus.Open => "open",
        CaseStatus.Decided => "decided",
        CaseStatus.Appealed => "appealed",
        CaseStatus.Closed => "closed",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown case status."),
    };

    public static string ToName(this AppealStatus status) => status switch
    {
        AppealStatus.Pending => "pending",
        AppealStatus.Upheld => "upheld",
        AppealStatus.Overturned => "overturned",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown appeal status."),
    };

    public static bool TryParseTarget(string? name, out ModerationTargetKind kind) =>
        TryParse(name, Enum.GetValues<ModerationTargetKind>(), ToName, out kind);

    public static bool TryParseDisposition(string? name, out Disposition disposition) =>
        TryParse(name, Enum.GetValues<Disposition>(), ToName, out disposition);

    public static bool TryParseStatus(string? name, out CaseStatus status) =>
        TryParse(name, Enum.GetValues<CaseStatus>(), ToName, out status);

    public static bool TryParseAppealStatus(string? name, out AppealStatus status) =>
        TryParse(name, Enum.GetValues<AppealStatus>(), ToName, out status);

    private static bool TryParse<T>(string? name, T[] values, Func<T, string> toName, out T value)
        where T : struct, Enum
    {
        var wanted = name?.Trim().ToLowerInvariant();
        foreach (var candidate in values)
        {
            if (toName(candidate) == wanted)
            {
                value = candidate;
                return true;
            }
        }

        value = default;
        return false;
    }
}
