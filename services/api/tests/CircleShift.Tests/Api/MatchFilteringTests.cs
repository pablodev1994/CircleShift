using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CircleShift.Infrastructure.Persistence;
using CircleShift.Infrastructure.Seeding;
using Microsoft.EntityFrameworkCore;

namespace CircleShift.Tests.Api;

/// <summary>
/// Blocked pairs never meet through matching, in either direction, whoever
/// blocked whom and however strong the match would be; and the ranked list is
/// a pure function of the data: same order on every call, ties broken by
/// publication time and then post id, every limit a prefix of the full list.
/// Each test uses its own skill category so the shared in-memory board of
/// this class can't leak candidates between tests.
/// </summary>
public sealed class MatchFilteringTests(ExchangeApiFactory factory) : IClassFixture<ExchangeApiFactory>
{
    [Fact]
    public async Task A_block_hides_the_pair_from_each_other_in_both_directions_until_it_is_lifted()
    {
        await SeedCatalogAsync();
        var (me, meId) = await MemberAsync("career-me");
        var mine = await PostAsync(me, "request", "resume-review", "Review my engineering resume", "Two pages, junior engineering roles.");

        // The strongest candidate: same skill and the same words.
        var (strong, strongId) = await MemberAsync("career-strong");
        var strongPost = await PostAsync(strong, "offer", "resume-review", "Engineering resume review", "Junior engineering roles, two pages.");
        var (blocker, _) = await MemberAsync("career-blocker");
        var blockerPost = await PostAsync(blocker, "offer", "resume-review", "Resume review evenings", null);
        var (plain, _) = await MemberAsync("career-plain");
        var plainPost = await PostAsync(plain, "offer", "interview-practice", "Mock interviews", null);

        var before = await MatchesAsync(me, mine);
        Assert.Equal([strongPost, blockerPost, plainPost], Ids(before));
        var plainScore = ScoreOf(before, plainPost);

        // I block the strongest match; another member blocks me.
        Assert.Equal(HttpStatusCode.NoContent, (await me.PutAsync($"/api/v1/members/me/blocks/{strongId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await blocker.PutAsync($"/api/v1/members/me/blocks/{meId}")).StatusCode);

        var after = await MatchesAsync(me, mine);
        Assert.Equal([plainPost], Ids(after));
        Assert.Equal(1, after.GetProperty("eligible").GetInt32());
        Assert.Equal(plainScore, ScoreOf(after, plainPost));
        Assert.DoesNotContain("career-strong", after.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("career-blocker", after.GetRawText(), StringComparison.OrdinalIgnoreCase);

        // Neither side of either block sees the other from their own post.
        Assert.DoesNotContain(mine, Ids(await MatchesAsync(strong, strongPost)));
        Assert.DoesNotContain(mine, Ids(await MatchesAsync(blocker, blockerPost)));
        Assert.Contains(mine, Ids(await MatchesAsync(plain, plainPost)));

        // Repeating a block changes nothing.
        Assert.Equal(HttpStatusCode.NoContent, (await me.PutAsync($"/api/v1/members/me/blocks/{strongId}")).StatusCode);
        Assert.Equal(after.GetRawText(), (await MatchesAsync(me, mine)).GetRawText());

        // Lifting my block brings the pair back, with the same score as before.
        Assert.Equal(HttpStatusCode.NoContent, (await me.DeleteAsync($"/api/v1/members/me/blocks/{strongId}")).StatusCode);
        var lifted = await MatchesAsync(me, mine);
        Assert.Equal([strongPost, plainPost], Ids(lifted));
        Assert.Equal(ScoreOf(before, strongPost), ScoreOf(lifted, strongPost));
        Assert.Contains(mine, Ids(await MatchesAsync(strong, strongPost)));

        // The other member's block still holds: only they can lift it.
        Assert.DoesNotContain(blockerPost, Ids(lifted));
        Assert.DoesNotContain(mine, Ids(await MatchesAsync(blocker, blockerPost)));
    }

    [Fact]
    public async Task A_block_with_a_member_also_drops_them_as_a_reciprocal_partner_signal()
    {
        await SeedCatalogAsync();
        var (me, meId) = await MemberAsync("home-me");
        var mine = await PostAsync(me, "request", "bike-repair", "Fix my gears", null);
        await PostAsync(me, "offer", "gardening", "Balcony gardening tips", null);

        // Would give back what I offer, but blocked me.
        var (reciprocal, _) = await MemberAsync("home-reciprocal");
        var reciprocalPost = await PostAsync(reciprocal, "offer", "bike-repair", "Bike repair basics", null);
        await PostAsync(reciprocal, "request", "gardening", "Help with my balcony", null);
        var (other, _) = await MemberAsync("home-other");
        var otherPost = await PostAsync(other, "offer", "bike-repair", "Brake tuning", null);

        var before = await MatchesAsync(me, mine);
        Assert.Equal([reciprocalPost, otherPost], Ids(before));
        Assert.Contains("reciprocal_skill", Codes(before, reciprocalPost));

        Assert.Equal(HttpStatusCode.NoContent, (await reciprocal.PutAsync($"/api/v1/members/me/blocks/{meId}")).StatusCode);

        var after = await MatchesAsync(me, mine);
        Assert.Equal([otherPost], Ids(after));
        Assert.Equal(ScoreOf(before, otherPost), ScoreOf(after, otherPost));
        Assert.DoesNotContain("reciprocal_skill", after.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ranking_is_deterministic_with_ties_broken_by_publication_time_then_post_id()
    {
        await SeedCatalogAsync();
        var (me, _) = await MemberAsync("tech-me");
        var mine = await PostAsync(me, "request", "typescript", "Typed clients for REST endpoints", null);

        var (strong, _) = await MemberAsync("tech-strong");
        var strongPost = await PostAsync(strong, "offer", "typescript", "Typed REST clients", null);

        // Equal scores (same skill, no shared words), published at the same instant.
        var tied = new List<Guid>();
        for (var i = 0; i < 4; i++)
        {
            var (author, _) = await MemberAsync($"tech-tie-{i}");
            tied.Add(await PostAsync(author, "offer", "typescript", $"Lesson number {i}", null));
        }

        // Same score again, published one minute apart after the tied group, the
        // lowest id first — so newest-first is the reverse of id order here.
        var staggered = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            var (author, _) = await MemberAsync($"tech-late-{i}");
            staggered.Add(await PostAsync(author, "offer", "typescript", $"Workshop part {i}", null));
        }

        // Lower score: a related skill in the same category, published last.
        var (related, _) = await MemberAsync("tech-related");
        var relatedPost = await PostAsync(related, "offer", "python-basics", "Python scripting", null);

        var instant = DateTimeOffset.Parse("2026-12-01T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        await SetPublishedAtAsync(tied, instant);
        var byId = staggered.Order().ToList();
        for (var i = 0; i < byId.Count; i++)
        {
            await SetPublishedAtAsync([byId[i]], instant.AddMinutes(i + 1));
        }

        await SetPublishedAtAsync([strongPost], instant.AddMinutes(-30));
        await SetPublishedAtAsync([relatedPost], instant.AddMinutes(10));

        var body = await MatchesAsync(me, mine, 20);
        var expected = new List<Guid> { strongPost };
        expected.AddRange(staggered.OrderDescending());
        expected.AddRange(tied.Order());
        expected.Add(relatedPost);
        Assert.Equal(expected, Ids(body));

        var scores = body.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("score").GetDouble()).ToList();
        Assert.True(scores[0] > scores[1]);
        Assert.Single(scores.Skip(1).Take(7).Distinct());
        Assert.True(scores[7] > scores[8]);

        // Every call gives exactly the same body, and every limit is a prefix of the full list.
        for (var call = 0; call < 3; call++)
        {
            Assert.Equal(body.GetRawText(), (await MatchesAsync(me, mine, 20)).GetRawText());
        }

        for (var limit = 1; limit <= expected.Count; limit++)
        {
            var page = await MatchesAsync(me, mine, limit);
            Assert.Equal(expected.Take(limit), Ids(page));
            Assert.Equal(expected.Count, page.GetProperty("eligible").GetInt32());
        }
    }

    [Fact]
    public async Task Hiding_a_profile_removes_its_posts_from_matches_until_it_is_visible_again()
    {
        await SeedCatalogAsync();
        var (me, _) = await MemberAsync("well-me");
        var mine = await PostAsync(me, "request", "yoga-basics", "Morning stretches", null);
        var (author, _) = await MemberAsync("well-author");
        var authorPost = await PostAsync(author, "offer", "yoga-basics", "Gentle yoga", null);

        Assert.Equal([authorPost], Ids(await MatchesAsync(me, mine)));

        await author.SetProfileAsync("Match well-author", "hidden");
        var hidden = await MatchesAsync(me, mine);
        Assert.Empty(Ids(hidden));
        Assert.Equal(0, hidden.GetProperty("eligible").GetInt32());

        await author.SetProfileAsync("Match well-author", "public");
        Assert.Equal([authorPost], Ids(await MatchesAsync(me, mine)));
    }

    private static List<Guid> Ids(JsonElement body) =>
        [.. body.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("post").GetProperty("id").GetGuid())];

    private static double ScoreOf(JsonElement body, Guid postId) =>
        body.GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("post").GetProperty("id").GetGuid() == postId)
            .GetProperty("score").GetDouble();

    private static List<string?> Codes(JsonElement body, Guid postId) =>
        [.. body.GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("post").GetProperty("id").GetGuid() == postId)
            .GetProperty("reasons").EnumerateArray().Select(reason => reason.GetProperty("code").GetString())];

    private static async Task<JsonElement> MatchesAsync(ApiSession member, Guid postId, int limit = 10)
    {
        var response = await member.Client.GetAsync($"/api/v1/matches?postId={postId}&limit={limit}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private Task SetPublishedAtAsync(IReadOnlyCollection<Guid> postIds, DateTimeOffset publishedAt) =>
        factory.WithServiceAsync<int, CircleShiftDbContext>(async db =>
        {
            foreach (var post in await db.Posts.Where(post => postIds.Contains(post.Id)).ToListAsync())
            {
                db.Entry(post).Property(entity => entity.PublishedAt).CurrentValue = publishedAt;
            }

            return await db.SaveChangesAsync();
        });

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

    private static async Task<Guid> PostAsync(ApiSession author, string kind, string skill, string title, string? body)
    {
        var response = await author.PostAsync("/api/v1/posts", new { kind, skill, title, body, sessionMinutes = 60, publish = true });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }
}
