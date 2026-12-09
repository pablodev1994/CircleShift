using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CircleShift.Domain.Matching;
using CircleShift.Infrastructure.Persistence;
using CircleShift.Infrastructure.Seeding;
using Microsoft.EntityFrameworkCore;

namespace CircleShift.Tests.Api;

public sealed class MatchFeedbackTests(ExchangeApiFactory factory) : IClassFixture<ExchangeApiFactory>
{
    [Fact]
    public async Task Feedback_is_stored_with_the_ranking_snapshot_and_shown_back_without_reordering()
    {
        await SeedCatalogAsync();
        var (me, meId) = await MemberAsync("fb-me");
        var mine = await PostAsync(me, "request", "portrait-photography", "Portrait lighting for my studio", "Natural light portraits.");
        var (strong, _) = await MemberAsync("fb-strong");
        var strongPost = await PostAsync(strong, "offer", "portrait-photography", "Studio portrait lighting", "Natural light portraits.");
        var (weak, _) = await MemberAsync("fb-weak");
        var weakPost = await PostAsync(weak, "offer", "photo-editing", "Album layouts", null);

        var before = await MatchesAsync(me, mine);
        Assert.All(before.GetProperty("items").EnumerateArray(), item => Assert.Equal(JsonValueKind.Null, item.GetProperty("feedback").ValueKind));

        var response = await me.PutAsync($"/api/v1/matches/{mine}/feedback/{weakPost}", new { verdict = "not_relevant", reason = "wrong_skill" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stored = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("not_relevant", stored.GetProperty("verdict").GetString());
        Assert.Equal("wrong_skill", stored.GetProperty("reason").GetString());
        Assert.Equal(2, stored.GetProperty("rank").GetInt32());
        Assert.Equal("keyword-v1", stored.GetProperty("modelVersion").GetString());
        Assert.True(stored.GetProperty("changed").GetBoolean());
        var weakScore = before.GetProperty("items")[1].GetProperty("score").GetDouble();
        Assert.Equal(weakScore, stored.GetProperty("score").GetDouble());

        // The same verdict again changes nothing, including the snapshot time.
        factory.Clock.Advance(TimeSpan.FromMinutes(5));
        var again = await (await me.PutAsync($"/api/v1/matches/{mine}/feedback/{weakPost}", new { verdict = "not_relevant", reason = "wrong_skill" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(again.GetProperty("changed").GetBoolean());
        Assert.Equal(stored.GetProperty("updatedAt").GetDateTimeOffset(), again.GetProperty("updatedAt").GetDateTimeOffset());

        Assert.Equal(HttpStatusCode.OK, (await me.PutAsync($"/api/v1/matches/{mine}/feedback/{strongPost}", new { verdict = "helpful" })).StatusCode);

        // Feedback is shown back to its author but never reorders or rescores the list.
        var after = await MatchesAsync(me, mine);
        var items = after.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([strongPost, weakPost], items.Select(item => item.GetProperty("post").GetProperty("id").GetGuid()));
        Assert.Equal(
            before.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("score").GetDouble()),
            items.Select(item => item.GetProperty("score").GetDouble()));
        Assert.Equal("helpful", items[0].GetProperty("feedback").GetProperty("verdict").GetString());
        Assert.Equal(JsonValueKind.Null, items[0].GetProperty("feedback").GetProperty("reason").ValueKind);
        Assert.Equal("wrong_skill", items[1].GetProperty("feedback").GetProperty("reason").GetString());

        // Changing my mind replaces the verdict; one row per pair.
        var changed = await (await me.PutAsync($"/api/v1/matches/{mine}/feedback/{weakPost}", new { verdict = "helpful" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(changed.GetProperty("changed").GetBoolean());
        Assert.Equal(JsonValueKind.Null, changed.GetProperty("reason").ValueKind);
        Assert.Equal(2, await FeedbackCountAsync(meId));

        // Withdrawing is idempotent.
        Assert.Equal(HttpStatusCode.NoContent, (await me.DeleteAsync($"/api/v1/matches/{mine}/feedback/{weakPost}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await me.DeleteAsync($"/api/v1/matches/{mine}/feedback/{weakPost}")).StatusCode);
        Assert.Equal(1, await FeedbackCountAsync(meId));
        var withdrawn = await MatchesAsync(me, mine);
        Assert.Equal(JsonValueKind.Null, withdrawn.GetProperty("items")[1].GetProperty("feedback").ValueKind);

        // Others never see my verdicts on their own matches.
        var theirs = await MatchesAsync(strong, strongPost);
        Assert.All(theirs.GetProperty("items").EnumerateArray(), item => Assert.Equal(JsonValueKind.Null, item.GetProperty("feedback").ValueKind));
    }

    [Fact]
    public async Task Feedback_needs_a_currently_eligible_suggestion_for_your_own_published_post()
    {
        await SeedCatalogAsync();
        var (me, meId) = await MemberAsync("fe-me");
        var mine = await PostAsync(me, "request", "gardening", "Balcony gardening", null);
        var draft = await PostAsync(me, "request", "gardening", "Balcony herbs", null, publish: false);
        var (other, otherId) = await MemberAsync("fe-other");
        var theirs = await PostAsync(other, "offer", "gardening", "Balcony vegetables", null);
        var sameKind = await PostAsync(other, "request", "gardening", "Indoor plants", null);
        var otherCategory = await PostAsync(other, "offer", "react", "React hooks", null);
        var (stranger, _) = await MemberAsync("fe-stranger");

        // Not my post, a draft, or a post that's not among the suggestions.
        await ExpectAsync(stranger, mine, theirs, HttpStatusCode.NotFound, "matches.post_not_found");
        await ExpectAsync(me, draft, theirs, HttpStatusCode.Conflict, "matches.post_not_published");
        await ExpectAsync(me, mine, sameKind, HttpStatusCode.NotFound, "matches.candidate_not_found");
        await ExpectAsync(me, mine, otherCategory, HttpStatusCode.NotFound, "matches.candidate_not_found");
        await ExpectAsync(me, mine, mine, HttpStatusCode.NotFound, "matches.candidate_not_found");
        await ExpectAsync(me, mine, Guid.NewGuid(), HttpStatusCode.NotFound, "matches.candidate_not_found");

        // Bad verdicts and reasons.
        await ExpectAsync(me, mine, theirs, HttpStatusCode.UnprocessableEntity, "matches.feedback_verdict_invalid", new { verdict = "love it" });
        await ExpectAsync(me, mine, theirs, HttpStatusCode.UnprocessableEntity, "matches.feedback_verdict_invalid", new { verdict = (string?)null });
        await ExpectAsync(me, mine, theirs, HttpStatusCode.UnprocessableEntity, "matches.feedback_reason_invalid", new { verdict = "helpful", reason = "other" });
        await ExpectAsync(me, mine, theirs, HttpStatusCode.UnprocessableEntity, "matches.feedback_reason_invalid", new { verdict = "not_relevant", reason = "they are rude" });

        // A block either way makes the suggestion disappear, and feedback with it — same answer as an unknown post.
        Assert.Equal(HttpStatusCode.NoContent, (await other.PutAsync($"/api/v1/members/me/blocks/{meId}")).StatusCode);
        await ExpectAsync(me, mine, theirs, HttpStatusCode.NotFound, "matches.candidate_not_found");
        Assert.Equal(HttpStatusCode.NoContent, (await other.DeleteAsync($"/api/v1/members/me/blocks/{meId}")).StatusCode);

        // A hidden profile too.
        await other.SetProfileAsync("Match fe-other", "hidden");
        await ExpectAsync(me, mine, theirs, HttpStatusCode.NotFound, "matches.candidate_not_found");
        await other.SetProfileAsync("Match fe-other", "members");
        Assert.Equal(HttpStatusCode.OK, (await me.PutAsync($"/api/v1/matches/{mine}/feedback/{theirs}", new { verdict = "helpful" })).StatusCode);

        Assert.Equal(0, await FeedbackCountAsync(otherId));
        Assert.Equal(1, await FeedbackCountAsync(meId));

        using var visitor = factory.NewSession();
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await visitor.Client.PutAsJsonAsync($"/api/v1/matches/{mine}/feedback/{theirs}", new { verdict = "helpful" })).StatusCode);
    }

    [Fact]
    public void Feedback_rules_hold_in_the_domain()
    {
        var now = DateTimeOffset.Parse("2026-12-09T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var feedback = MatchFeedback.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), MatchVerdict.NotRelevant, " times_dont_fit ", "keyword-v1", 0.5, 3, now);
        Assert.Equal("times_dont_fit", feedback.Reason);
        Assert.False(feedback.Update(MatchVerdict.NotRelevant, "times_dont_fit", "keyword-v1", 0.7, 1, now.AddHours(1)));
        Assert.Equal(3, feedback.Rank);
        Assert.True(feedback.Update(MatchVerdict.Helpful, null, "semantic-v1+mock-hash-v1@256", 0.7, 1, now.AddHours(1)));
        Assert.Null(feedback.Reason);
        Assert.Equal(1, feedback.Rank);
        Assert.Throws<ArgumentException>(() => feedback.Update(MatchVerdict.NotRelevant, null, "keyword-v1", 1.5, 1, now));
        Assert.Throws<ArgumentException>(() => feedback.Update(MatchVerdict.NotRelevant, null, "keyword-v1", 0.5, 0, now));
        Assert.Equal(MatchFeedbackReasons.All, MatchFeedbackReasons.All.Distinct());
    }

    private async Task ExpectAsync(ApiSession session, Guid postId, Guid candidateId, HttpStatusCode status, string code, object? body = null)
    {
        var response = await session.PutAsync($"/api/v1/matches/{postId}/feedback/{candidateId}", body ?? new { verdict = "helpful" });
        var error = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((status, code), (response.StatusCode, error.GetProperty("code").GetString()));
    }

    private static Task<JsonElement> MatchesAsync(ApiSession session, Guid postId) =>
        session.Client.GetFromJsonAsync<JsonElement>($"/api/v1/matches?postId={postId}");

    private Task<int> FeedbackCountAsync(Guid memberId) =>
        factory.WithServiceAsync<int, CircleShiftDbContext>(db => db.MatchFeedback.CountAsync(item => item.MemberId == memberId));

    private Task SeedCatalogAsync() =>
        factory.WithServiceAsync<SeedResult, DemoDataSeeder>(seeder => seeder.SeedAsync(includeDemoMembers: false));

    private async Task<(ApiSession Session, Guid Id)> MemberAsync(string prefix)
    {
        var session = factory.NewSession();
        var name = $"Match {prefix}";
        var id = await session.RegisterAsync($"{prefix}-{Guid.NewGuid():N}@example.org", name);
        await session.SetProfileAsync(name, "members");
        return (session, id);
    }

    private static async Task<Guid> PostAsync(ApiSession author, string kind, string skill, string title, string? body, bool publish = true)
    {
        var response = await author.PostAsync("/api/v1/posts", new { kind, skill, title, body, sessionMinutes = 60, publish });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }
}
