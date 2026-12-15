using CircleShift.Domain;
using CircleShift.Domain.Moderation;

namespace CircleShift.Tests.Domain;

public sealed class ModerationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Sanitize_folds_lookalikes_and_drops_invisible_and_control_characters()
    {
        var text = ModerationText.Sanitize("​ｅｍａｉｌ me‮ now\u0007\r\nok\t ");

        Assert.Equal("email me now\nok", text);
    }

    [Fact]
    public void Sanitize_caps_the_length_without_splitting_a_surrogate_pair()
    {
        var text = ModerationText.Sanitize(new string('a', ModerationText.MaxLength - 1) + "😀😀");

        Assert.Equal(ModerationText.MaxLength - 1, text.Length);
    }

    [Theory]
    [InlineData("Write to ana.p@example.org please", "contact_sharing", "ana.p@example.org")]
    [InlineData("Call +57 300 123 4567 tonight", "contact_sharing", "+57 300 123 4567")]
    [InlineData("Add me on WhatsApp", "contact_sharing", "WhatsApp")]
    [InlineData("Only $20 per session", "paid_service", "$20")]
    [InlineData("It costs 50 euros", "paid_service", "50 euros")]
    [InlineData("See www.spam.example/now", "spam", "www.spam.example/now")]
    [InlineData("My student is 15 years old", "minor_safety", "15 years old")]
    public void Rules_point_at_the_matching_span(string text, string label, string excerpt)
    {
        var match = Assert.Single(ModerationRules.Check(text), suggestion => suggestion.Label == label);

        Assert.Equal(excerpt, text.Substring(match.Start, match.Length));
        Assert.Null(match.Confidence);
    }

    [Theory]
    [InlineData("Brake tune-up for a 30 years old bike")]
    [InlineData("Sessions of 45 minutes on 2026-12-20")]
    [InlineData("Spanish conversation practice in the park")]
    public void Rules_leave_ordinary_posts_alone(string text) => Assert.Empty(ModerationRules.Check(text));

    [Fact]
    public void Suggested_labels_must_be_known_and_inside_the_text()
    {
        Assert.True(new SuggestedLabel("spam", 0.5, 0, 4).IsValidFor("spam!"));
        Assert.False(new SuggestedLabel("safe", 0.5, 0, 4).IsValidFor("spam!"));
        Assert.False(new SuggestedLabel("other", 0.5, 0, 4).IsValidFor("spam!"));
        Assert.False(new SuggestedLabel("spam", 0.5, 3, 4).IsValidFor("spam!"));
        Assert.False(new SuggestedLabel("spam", 1.5, 0, 4).IsValidFor("spam!"));
        Assert.False(new SuggestedLabel("spam", double.NaN, 0, 4).IsValidFor("spam!"));
    }

    [Fact]
    public void A_decision_records_outcome_reason_moderator_and_policy_version()
    {
        var subject = Guid.NewGuid();
        var moderator = Guid.NewGuid();
        var opened = Open(subject);
        opened.AddReport(Now);

        opened.Decide(moderator, 2, Disposition.ContentHidden, "contact_sharing", " Phone number in a public post ", Now.AddHours(1));

        Assert.Equal(CaseStatus.Decided, opened.Status);
        Assert.Equal(Disposition.ContentHidden, opened.Disposition);
        Assert.Equal("contact_sharing", opened.DecisionReason);
        Assert.Equal("Phone number in a public post", opened.DecisionNote);
        Assert.Equal(moderator, opened.DecidedById);
        Assert.Equal(ModerationPolicy.CurrentVersion, opened.DecisionPolicyVersion);
        Assert.Equal(3, opened.Version);
    }

    [Theory]
    [InlineData("no_action", "spam", null, "moderation.reason_invalid")]
    [InlineData("warning", "no_violation", null, "moderation.reason_invalid")]
    [InlineData("warning", "made_up", null, "moderation.reason_invalid")]
    [InlineData("warning", "other", null, "moderation.note_required")]
    public void Decisions_need_a_matching_reason(string disposition, string reason, string? note, string code)
    {
        var opened = Open(Guid.NewGuid());
        Assert.True(ModerationNames.TryParseDisposition(disposition, out var parsed));

        var error = Assert.Throws<DomainException>(() => opened.Decide(Guid.NewGuid(), 1, parsed, reason, note, Now));

        Assert.Equal(code, error.Code);
        Assert.Equal(CaseStatus.Open, opened.Status);
    }

    [Fact]
    public void Only_posts_can_be_hidden_and_nobody_decides_about_themselves_or_twice()
    {
        var subject = Guid.NewGuid();
        var message = ModerationCase.Open(Guid.NewGuid(), ModerationTargetKind.Message, Guid.NewGuid(), subject, "hi", "off", null, Now);
        Assert.Equal(
            "moderation.disposition_invalid",
            Assert.Throws<DomainException>(() => message.Decide(Guid.NewGuid(), 1, Disposition.ContentHidden, "spam", null, Now)).Code);
        Assert.Equal(
            "moderation.conflict_of_interest",
            Assert.Throws<DomainException>(() => message.Decide(subject, 1, Disposition.Warning, "spam", null, Now)).Code);
        Assert.Equal(
            "moderation.stale_version",
            Assert.Throws<DomainException>(() => message.Decide(Guid.NewGuid(), 7, Disposition.Warning, "spam", null, Now)).Code);

        message.Decide(Guid.NewGuid(), 1, Disposition.NoAction, ModerationPolicy.NoViolation, null, Now);
        Assert.Equal(
            "moderation.already_decided",
            Assert.Throws<DomainException>(() => message.Decide(Guid.NewGuid(), 2, Disposition.Warning, "spam", null, Now)).Code);
    }

    [Fact]
    public void The_affected_member_appeals_once_and_another_moderator_decides()
    {
        var subject = Guid.NewGuid();
        var moderator = Guid.NewGuid();
        var opened = Open(subject);
        opened.Decide(moderator, 1, Disposition.Warning, "harassment", null, Now);

        Assert.Equal(
            "moderation.case_not_found",
            Assert.Throws<DomainException>(() => ModerationAppeal.File(Guid.NewGuid(), opened, Guid.NewGuid(), "It was a joke between friends.", Now)).Code);
        Assert.Equal(
            "appeal.statement_length",
            Assert.Throws<DomainException>(() => ModerationAppeal.File(Guid.NewGuid(), opened, subject, "no", Now)).Code);

        var appeal = ModerationAppeal.File(Guid.NewGuid(), opened, subject, "It was a joke between friends.", Now);
        Assert.Equal(CaseStatus.Appealed, opened.Status);
        Assert.Equal(
            "appeal.not_appealable",
            Assert.Throws<DomainException>(() => ModerationAppeal.File(Guid.NewGuid(), opened, subject, "Second try at an appeal.", Now)).Code);

        Assert.Equal("appeal.same_moderator", Assert.Throws<DomainException>(() => appeal.Decide(opened, moderator, true, "ok", Now)).Code);
        Assert.Equal("appeal.note_required", Assert.Throws<DomainException>(() => appeal.Decide(opened, Guid.NewGuid(), true, " ", Now)).Code);

        appeal.Decide(opened, Guid.NewGuid(), overturn: true, "Context shows banter.", Now);
        Assert.Equal(AppealStatus.Overturned, appeal.Status);
        Assert.Equal(CaseStatus.Closed, opened.Status);
        Assert.Equal("appeal.already_decided", Assert.Throws<DomainException>(() => appeal.Decide(opened, Guid.NewGuid(), false, "no", Now)).Code);
    }

    [Fact]
    public void No_action_decisions_cannot_be_appealed()
    {
        var subject = Guid.NewGuid();
        var opened = Open(subject);
        opened.Decide(Guid.NewGuid(), 1, Disposition.NoAction, ModerationPolicy.NoViolation, null, Now);

        Assert.Equal(
            "appeal.not_appealable",
            Assert.Throws<DomainException>(() => ModerationAppeal.File(Guid.NewGuid(), opened, subject, "Nothing happened but still.", Now)).Code);
    }

    [Theory]
    [InlineData("made_up", null, "report.reason_invalid")]
    [InlineData("other", "  ", "report.note_required")]
    [InlineData("spam", "bad\u0000note", "report.note_invalid")]
    public void Reports_need_a_listed_reason(string reason, string? note, string code) =>
        Assert.Equal(code, Assert.Throws<DomainException>(() => ModerationReport.File(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), reason, note, Now)).Code);

    [Theory]
    [InlineData("Meet on 2026-12-20 18:30 at the library.")]
    [InlineData("Meet on 20/12/2026 18.30 sharp.")]
    [InlineData("Starts 2026-12-20 9:05, ends 2026-12-20 10:15.")]
    [InlineData("Saturday 20.12.2026 at the park.")]
    public void Dates_and_times_are_not_phone_numbers(string text) =>
        Assert.DoesNotContain(ModerationRules.Check(text), label => label.Label == "contact_sharing");

    [Theory]
    [InlineData("Call 600 111 222 tonight.", "600 111 222")]
    [InlineData("Text +34 600-111-222.", "+34 600-111-222")]
    [InlineData("On 2026-12-20 call 600 111 222.", "600 111 222")]
    public void Phone_numbers_next_to_dates_are_still_found(string text, string phone)
    {
        var label = Assert.Single(ModerationRules.Check(text), label => label.Label == "contact_sharing");
        Assert.Equal(phone, text.Substring(label.Start, label.Length));
    }

    private static ModerationCase Open(Guid subject) =>
        ModerationCase.Open(Guid.NewGuid(), ModerationTargetKind.Post, Guid.NewGuid(), subject, "Some evidence", "ok", "mock-keyword-v1", Now);
}
