namespace CircleShift.Domain.Matching;

/// <summary>
/// The composite match score from ADR 0003:
/// <c>0.55 × compatibility + 0.25 × reciprocal + 0.20 × availability</c>,
/// every component normalized to [0, 1] first. The weights are starting
/// hypotheses to be checked against the labelled evaluation set, not a
/// validated ranking. The score is recommendation metadata only: eligibility
/// (visibility, blocks, languages) is decided before scoring and never by it.
/// </summary>
public static class MatchScore
{
    public const double CompatibilityWeight = 0.55;
    public const double ReciprocalWeight = 0.25;
    public const double AvailabilityWeight = 0.20;

    /// <summary>Compatibility credit for offering/requesting exactly the same catalog skill.</summary>
    public const double SameSkillCredit = 0.6;

    /// <summary>Compatibility credit for a different skill in the same catalog category.</summary>
    public const double SameCategoryCredit = 0.2;

    /// <summary>
    /// Compatibility credit for fully similar post text, scaled by the text
    /// similarity: embedding similarity when both posts have a current vector,
    /// otherwise keyword similarity.
    /// </summary>
    public const double KeywordCredit = 0.4;

    /// <summary>The ranking formula with embedding similarity; reported as <c>semantic-v1+&lt;embedding model&gt;</c>.</summary>
    public const string SemanticModelVersion = "semantic-v1";

    /// <summary>How many sessions' worth of shared time counts as full availability overlap.</summary>
    public const int SessionsForFullAvailability = 3;

    /// <summary>The look-ahead used to measure shared weekly availability.</summary>
    public static readonly TimeSpan AvailabilityHorizon = TimeSpan.FromDays(14);

    public const int ScoreDecimals = 4;

    /// <summary>At most this many shared keywords are named in a reason.</summary>
    public const int MaxKeywordsShown = 5;

    public static MatchComponents Components(MatchSignals signals)
    {
        ArgumentNullException.ThrowIfNull(signals);
        var text = Clamp(signals.SemanticSimilarity ?? signals.KeywordSimilarity);
        var skill = signals.Skill switch
        {
            SkillRelation.Same => SameSkillCredit,
            SkillRelation.SameCategory => SameCategoryCredit,
            _ => 0,
        };

        var compatibility = Clamp(skill + (KeywordCredit * text));
        var reciprocal = signals.ReciprocalSkills.Count > 0 ? 1 : 0;
        var availability = signals.SessionMinutes <= 0
            ? 0
            : Clamp(signals.SharedAvailabilityMinutes / (double)(signals.SessionMinutes * SessionsForFullAvailability));

        return new MatchComponents(Round(compatibility), reciprocal, Round(availability));
    }

    public static double Combine(MatchComponents components)
    {
        ArgumentNullException.ThrowIfNull(components);
        return Round(
            (CompatibilityWeight * components.Compatibility)
            + (ReciprocalWeight * components.Reciprocal)
            + (AvailabilityWeight * components.Availability));
    }

    /// <summary>
    /// The user-visible reasons, in a fixed order. Only facts both members can
    /// already see (public post text, catalog skills, profile languages) are
    /// named; shared availability is reported without numbers.
    /// </summary>
    public static IReadOnlyList<MatchReason> Reasons(MatchSignals signals, string skillName)
    {
        ArgumentNullException.ThrowIfNull(signals);
        var reasons = new List<MatchReason>();
        switch (signals.Skill)
        {
            case SkillRelation.Same:
                reasons.Add(new MatchReason(MatchReasonCodes.SameSkill, Skills: [skillName]));
                break;
            case SkillRelation.SameCategory:
                reasons.Add(new MatchReason(MatchReasonCodes.RelatedSkill, Skills: [skillName]));
                break;
        }

        if (signals.SharedKeywords.Count > 0)
        {
            reasons.Add(new MatchReason(MatchReasonCodes.SharedKeywords, Keywords: [.. signals.SharedKeywords.Take(MaxKeywordsShown)]));
        }

        if (signals.ReciprocalSkills.Count > 0)
        {
            reasons.Add(new MatchReason(MatchReasonCodes.ReciprocalSkill, Skills: signals.ReciprocalSkills));
        }

        if (signals.SharedAvailabilityMinutes > 0)
        {
            reasons.Add(new MatchReason(MatchReasonCodes.AvailabilityOverlap));
        }

        if (signals.SharedLanguages.Count > 0)
        {
            reasons.Add(new MatchReason(MatchReasonCodes.SharedLanguage, Languages: signals.SharedLanguages));
        }

        return reasons;
    }

    private static double Clamp(double value) => double.IsNaN(value) ? 0 : Math.Clamp(value, 0, 1);

    private static double Round(double value) => Math.Round(value, ScoreDecimals, MidpointRounding.AwayFromZero);
}

public enum SkillRelation
{
    /// <summary>Different category; only possible through keywords, which retrieval does not use on its own.</summary>
    Unrelated,
    SameCategory,
    Same,
}

/// <summary>
/// What is known about one candidate post relative to the member's own post.
/// <see cref="SemanticSimilarity"/> is set only when both posts have a vector of
/// their current text; it replaces the keyword similarity in the score, while
/// reasons still name only keywords both posts really share.
/// </summary>
public sealed record MatchSignals(
    SkillRelation Skill,
    double KeywordSimilarity,
    IReadOnlyList<string> SharedKeywords,
    IReadOnlyList<string> ReciprocalSkills,
    int SharedAvailabilityMinutes,
    int SessionMinutes,
    IReadOnlyList<string> SharedLanguages,
    double? SemanticSimilarity = null);

/// <summary>The normalized components, each in [0, 1].</summary>
public sealed record MatchComponents(double Compatibility, double Reciprocal, double Availability);

public sealed record MatchReason(
    string Code,
    IReadOnlyList<string>? Skills = null,
    IReadOnlyList<string>? Keywords = null,
    IReadOnlyList<string>? Languages = null);

public static class MatchReasonCodes
{
    public const string SameSkill = "same_skill";
    public const string RelatedSkill = "related_skill";
    public const string SharedKeywords = "shared_keywords";
    public const string ReciprocalSkill = "reciprocal_skill";
    public const string AvailabilityOverlap = "availability_overlap";
    public const string SharedLanguage = "shared_language";

    public static IReadOnlyList<string> All { get; } =
        [SameSkill, RelatedSkill, SharedKeywords, ReciprocalSkill, AvailabilityOverlap, SharedLanguage];
}
