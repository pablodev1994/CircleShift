namespace CircleShift.Domain.Matching;

/// <summary>
/// A member's verdict on one suggested match: was the other member's post a
/// useful suggestion for theirs? Kept once per member, own post and suggested
/// post (a new verdict replaces the old one), together with the ranking that
/// produced the suggestion, its score and its rank. Feedback is evaluation
/// data for the ranking (ADR 0003 §7); it never changes who is eligible or how
/// the current list is ordered.
/// </summary>
public sealed class MatchFeedback
{
    public const int ModelVersionMaxLength = 160;

    private MatchFeedback()
    {
    }

    public Guid MemberId { get; private set; }

    public Guid PostId { get; private set; }

    public Guid CandidatePostId { get; private set; }

    public MatchVerdict Verdict { get; private set; }

    /// <summary>Why a suggestion did not fit; only for <see cref="MatchVerdict.NotRelevant"/>.</summary>
    public string? Reason { get; private set; }

    public string ModelVersion { get; private set; } = string.Empty;

    public double Score { get; private set; }

    /// <summary>1-based position among all eligible candidates when the verdict was given.</summary>
    public int Rank { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public static MatchFeedback Create(
        Guid memberId,
        Guid postId,
        Guid candidatePostId,
        MatchVerdict verdict,
        string? reason,
        string modelVersion,
        double score,
        int rank,
        DateTimeOffset now)
    {
        var feedback = new MatchFeedback
        {
            MemberId = memberId,
            PostId = postId,
            CandidatePostId = candidatePostId,
            CreatedAt = now.ToUniversalTime(),
        };
        feedback.Update(verdict, reason, modelVersion, score, rank, now);
        return feedback;
    }

    /// <summary>
    /// Replaces the verdict. Returns false when nothing the member said changed,
    /// so repeating the same verdict keeps the original ranking snapshot.
    /// </summary>
    public bool Update(MatchVerdict verdict, string? reason, string modelVersion, double score, int rank, DateTimeOffset now)
    {
        reason = MatchFeedbackReasons.Normalize(verdict, reason);
        if (UpdatedAt != default && Verdict == verdict && Reason == reason)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(modelVersion) || modelVersion.Length > ModelVersionMaxLength)
        {
            throw new ArgumentException("A ranking model version is required.", nameof(modelVersion));
        }

        if (!double.IsFinite(score) || score is < 0 or > 1 || rank < 1)
        {
            throw new ArgumentException("Score must be in [0, 1] and rank at least 1.");
        }

        Verdict = verdict;
        Reason = reason;
        ModelVersion = modelVersion;
        Score = score;
        Rank = rank;
        UpdatedAt = now.ToUniversalTime();
        return true;
    }
}

public enum MatchVerdict
{
    Helpful,
    NotRelevant,
}

public static class MatchVerdictNames
{
    public const string Helpful = "helpful";
    public const string NotRelevant = "not_relevant";

    public static string ToName(this MatchVerdict verdict) => verdict switch
    {
        MatchVerdict.Helpful => Helpful,
        MatchVerdict.NotRelevant => NotRelevant,
        _ => throw new ArgumentOutOfRangeException(nameof(verdict)),
    };

    public static MatchVerdict Parse(string name) => TryParse(name, out var verdict)
        ? verdict
        : throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown verdict.");

    public static bool TryParse(string? name, out MatchVerdict verdict)
    {
        switch (name)
        {
            case Helpful:
                verdict = MatchVerdict.Helpful;
                return true;
            case NotRelevant:
                verdict = MatchVerdict.NotRelevant;
                return true;
            default:
                verdict = default;
                return false;
        }
    }
}

/// <summary>
/// The fixed reasons a member can give for "not relevant". A closed list
/// keeps feedback countable and free of personal text.
/// </summary>
public static class MatchFeedbackReasons
{
    public const string WrongSkill = "wrong_skill";
    public const string WrongLevel = "wrong_level";
    public const string TimesDontFit = "times_dont_fit";
    public const string AlreadyInTouch = "already_in_touch";
    public const string Other = "other";

    public static IReadOnlyList<string> All { get; } = [WrongSkill, WrongLevel, TimesDontFit, AlreadyInTouch, Other];

    public static string? Normalize(MatchVerdict verdict, string? reason)
    {
        reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (reason is null)
        {
            return null;
        }

        if (verdict != MatchVerdict.NotRelevant)
        {
            throw new DomainException("matches.feedback_reason_invalid", "A reason is only given for suggestions that were not relevant.");
        }

        if (!All.Contains(reason, StringComparer.Ordinal))
        {
            throw new DomainException(
                "matches.feedback_reason_invalid",
                $"Choose one of: {string.Join(", ", All)}.");
        }

        return reason;
    }
}
