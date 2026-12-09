using CircleShift.Domain.Matching;

namespace CircleShift.Tests.Domain;

public sealed class MatchScoreTests
{
    [Fact]
    public void Keywords_fold_case_and_accents_and_drop_short_and_filler_words()
    {
        Assert.Equal(
            ["fotografia", "portrait", "retratos", "studio"],
            KeywordBaseline.Keywords("Fotografía de RETRATOS — I can teach portrait studio to you!"));
        Assert.Empty(KeywordBaseline.Keywords("  "));
        Assert.Empty(KeywordBaseline.Keywords(null));
        Assert.Equal(["python3"], KeywordBaseline.Keywords("Python3, py, the"));
    }

    [Fact]
    public void Keyword_similarity_is_the_symmetric_jaccard_index()
    {
        var first = KeywordBaseline.Keywords("portrait lighting basics");
        var second = KeywordBaseline.Keywords("Portrait posing and lighting");

        var (similarity, shared) = KeywordBaseline.Compare(first, second);
        Assert.Equal(0.5, similarity);
        Assert.Equal(["lighting", "portrait"], shared);
        Assert.Equal(similarity, KeywordBaseline.Compare(second, first).Similarity);
        Assert.Equal((0d, (IReadOnlyList<string>)[]), KeywordBaseline.Compare(first, []));
    }

    [Fact]
    public void Components_are_normalized_and_combined_with_the_adr_weights()
    {
        var signals = new MatchSignals(SkillRelation.Same, 0.5, ["lighting"], ["Spreadsheets"], 90, 60, ["es"]);

        var components = MatchScore.Components(signals);

        Assert.Equal(new MatchComponents(0.8, 1, 0.5), components);
        Assert.Equal(Math.Round((0.55 * 0.8) + 0.25 + (0.20 * 0.5), 4), MatchScore.Combine(components));
    }

    [Theory]
    [InlineData(SkillRelation.Same, 0, 0, 0.6)]
    [InlineData(SkillRelation.Same, 1, 10_000, 1)]
    [InlineData(SkillRelation.SameCategory, 0, 0, 0.2)]
    [InlineData(SkillRelation.SameCategory, 0.25, 0, 0.3)]
    [InlineData(SkillRelation.Unrelated, 1, 0, 0.4)]
    public void Compatibility_and_availability_stay_within_zero_and_one(SkillRelation skill, double keywords, int sharedMinutes, double compatibility)
    {
        var components = MatchScore.Components(new MatchSignals(skill, keywords, [], [], sharedMinutes, 60, []));

        Assert.Equal(compatibility, components.Compatibility);
        Assert.InRange(components.Availability, 0, 1);
        Assert.InRange(MatchScore.Combine(components), 0, 1);
    }

    [Fact]
    public void Out_of_range_inputs_are_clamped()
    {
        var components = MatchScore.Components(new MatchSignals(SkillRelation.Same, double.NaN, [], [], -30, 0, []));

        Assert.Equal(new MatchComponents(0.6, 0, 0), components);
    }

    [Fact]
    public void Reasons_follow_a_fixed_order_and_never_carry_availability_numbers()
    {
        var signals = new MatchSignals(
            SkillRelation.SameCategory,
            0.4,
            ["alpha", "bravo", "charlie", "delta", "echo", "foxtrot"],
            ["React"],
            45,
            60,
            ["en", "es"]);

        var reasons = MatchScore.Reasons(signals, "Photo editing");

        Assert.Equal(
            [MatchReasonCodes.RelatedSkill, MatchReasonCodes.SharedKeywords, MatchReasonCodes.ReciprocalSkill, MatchReasonCodes.AvailabilityOverlap, MatchReasonCodes.SharedLanguage],
            reasons.Select(reason => reason.Code));
        Assert.Equal(["Photo editing"], reasons[0].Skills);
        Assert.Equal(MatchScore.MaxKeywordsShown, reasons[1].Keywords!.Count);
        Assert.Equal(["React"], reasons[2].Skills);
        Assert.Equal(new MatchReason(MatchReasonCodes.AvailabilityOverlap), reasons[3]);
        Assert.Equal(["en", "es"], reasons[4].Languages);
    }

    [Fact]
    public void A_bare_same_skill_match_explains_only_the_skill()
    {
        var reasons = MatchScore.Reasons(new MatchSignals(SkillRelation.Same, 0, [], [], 0, 60, []), "Gardening");

        var reason = Assert.Single(reasons);
        Assert.Equal(MatchReasonCodes.SameSkill, reason.Code);
        Assert.Equal(["Gardening"], reason.Skills);
        Assert.Null(reason.Keywords);
        Assert.Null(reason.Languages);
    }
}
