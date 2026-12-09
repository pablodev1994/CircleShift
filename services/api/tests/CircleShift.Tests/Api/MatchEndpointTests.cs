using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CircleShift.Infrastructure.Seeding;

namespace CircleShift.Tests.Api;

public sealed class MatchEndpointTests(ExchangeApiFactory factory) : IClassFixture<ExchangeApiFactory>
{
    [Fact]
    public async Task Matches_pass_every_hard_filter_before_they_are_ranked_and_explained()
    {
        await SeedCatalogAsync();
        var (me, meId) = await MemberAsync("me", "es", "en");
        await SetFullWeekAsync(me);
        var mine = await PostAsync(me, "request", "portrait-photography", "Portrait lighting for my studio", "Natural light portraits.");
        await PostAsync(me, "offer", "spreadsheets", "Spreadsheet formulas", "Budget sheets.");

        // Same skill, shared words, wants what I offer, overlapping week: the strongest match.
        var (best, _) = await MemberAsync("best", "es");
        await SetFullWeekAsync(best);
        var bestPost = await PostAsync(best, "offer", "portrait-photography", "Studio portrait lighting", "Natural light and flash portraits.");
        await PostAsync(best, "request", "spreadsheets", "Help with my spreadsheets", null);

        // Same skill only.
        var (plain, _) = await MemberAsync("plain");
        var plainPost = await PostAsync(plain, "offer", "portrait-photography", "Wedding photographs", "Ceremonies and receptions.");

        // Related skill in the same category, sharing words.
        var (related, _) = await MemberAsync("related");
        var relatedPost = await PostAsync(related, "offer", "photo-editing", "Editing portrait photos", "Retouch portraits.");

        // Never shown: other category, hidden author, blocks both ways, no shared language,
        // same kind as mine, a draft, an archived post and my own offers.
        var (other, _) = await MemberAsync("other");
        var otherCategory = await PostAsync(other, "offer", "react", "Portrait lighting in React", null);
        var (hidden, _) = await MemberAsync("hidden");
        var hiddenPost = await PostAsync(hidden, "offer", "portrait-photography", "Portrait lighting secrets", null);
        await hidden.SetProfileAsync("Hidden Member", "hidden");
        var (blocker, _) = await MemberAsync("blocker");
        var blockerPost = await PostAsync(blocker, "offer", "portrait-photography", "Portrait lighting class", null);
        Assert.Equal(HttpStatusCode.NoContent, (await blocker.PutAsync($"/api/v1/members/me/blocks/{meId}")).StatusCode);
        var (blocked, blockedId) = await MemberAsync("blocked");
        var blockedPost = await PostAsync(blocked, "offer", "portrait-photography", "Portrait lighting help", null);
        Assert.Equal(HttpStatusCode.NoContent, (await me.PutAsync($"/api/v1/members/me/blocks/{blockedId}")).StatusCode);
        var (french, _) = await MemberAsync("french", "fr");
        var frenchPost = await PostAsync(french, "offer", "portrait-photography", "Portrait lighting en studio", null);
        var (sameKind, _) = await MemberAsync("samekind");
        var sameKindPost = await PostAsync(sameKind, "request", "portrait-photography", "Portrait lighting wanted", null);
        var (drafter, _) = await MemberAsync("drafter");
        var draftPost = await PostAsync(drafter, "offer", "portrait-photography", "Portrait lighting draft", null, publish: false);
        var archivedPost = await PostAsync(drafter, "offer", "portrait-photography", "Portrait lighting archived", null);
        Assert.Equal(HttpStatusCode.OK, (await drafter.PostAsync($"/api/v1/posts/{archivedPost}/archive", new { version = 2 })).StatusCode);
        var myOffer = await PostAsync(me, "offer", "photo-editing", "Portrait lighting edits", null);

        var response = await me.Client.GetAsync($"/api/v1/matches?postId={mine}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(mine, body.GetProperty("post").GetProperty("id").GetGuid());
        Assert.Equal("keyword-v1", body.GetProperty("modelVersion").GetString());
        Assert.Equal("Suggested match, availability not yet confirmed", body.GetProperty("disclaimer").GetString());
        Assert.Equal(0.55, body.GetProperty("weights").GetProperty("compatibility").GetDouble());
        Assert.Equal(3, body.GetProperty("eligible").GetInt32());

        var items = body.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([bestPost, plainPost, relatedPost], items.Select(item => item.GetProperty("post").GetProperty("id").GetGuid()));
        Assert.DoesNotContain(
            items.Select(item => item.GetProperty("post").GetProperty("id").GetGuid()),
            id => new[] { otherCategory, hiddenPost, blockerPost, blockedPost, frenchPost, sameKindPost, draftPost, archivedPost, myOffer }.Contains(id));

        var top = items[0];
        Assert.Equal(1, top.GetProperty("components").GetProperty("reciprocal").GetDouble());
        Assert.Equal(1, top.GetProperty("components").GetProperty("availability").GetDouble());
        Assert.Equal(
            ["same_skill", "shared_keywords", "reciprocal_skill", "availability_overlap", "shared_language"],
            Codes(top));
        var reasons = top.GetProperty("reasons").EnumerateArray().ToList();
        Assert.Equal(["Portrait photography"], Strings(reasons[0], "skills"));
        Assert.Equal(["light", "lighting", "natural", "portrait", "portraits"], Strings(reasons[1], "keywords"));
        Assert.Equal(["Spreadsheets"], Strings(reasons[2], "skills"));
        Assert.Equal(["es"], Strings(reasons[4], "languages"));

        // No availability set and no languages: nothing invented.
        Assert.Equal(["same_skill"], Codes(items[1]));
        Assert.Equal(0, items[1].GetProperty("components").GetProperty("availability").GetDouble());
        Assert.Equal(0.33, items[1].GetProperty("score").GetDouble());
        Assert.Equal(["related_skill", "shared_keywords"], Codes(items[2]));

        var scores = items.Select(item => item.GetProperty("score").GetDouble()).ToList();
        Assert.Equal(scores.OrderDescending(), scores);
        Assert.All(scores, score => Assert.InRange(score, 0, 1));

        // Asking again gives exactly the same answer.
        Assert.Equal(body.GetRawText(), (await me.Client.GetFromJsonAsync<JsonElement>($"/api/v1/matches?postId={mine}")).GetRawText());

        // The limit cuts the ranked list.
        var limited = await me.Client.GetFromJsonAsync<JsonElement>($"/api/v1/matches?postId={mine}&limit=1");
        Assert.Equal(bestPost, Assert.Single(limited.GetProperty("items").EnumerateArray()).GetProperty("post").GetProperty("id").GetGuid());
        Assert.Equal(3, limited.GetProperty("eligible").GetInt32());
    }

    [Fact]
    public async Task Equal_scores_are_ordered_newest_first()
    {
        await SeedCatalogAsync();
        var (me, _) = await MemberAsync("tie-me");
        var mine = await PostAsync(me, "request", "meditation", "Calm mornings", null);
        var ids = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            var (author, _) = await MemberAsync($"tie-{i}");
            ids.Add(await PostAsync(author, "offer", "meditation", $"Session number {i}", null));
            factory.Clock.Advance(TimeSpan.FromSeconds(1));
        }

        var body = await me.Client.GetFromJsonAsync<JsonElement>($"/api/v1/matches?postId={mine}");
        var items = body.GetProperty("items").EnumerateArray().ToList();

        Assert.Equal(Enumerable.Reverse(ids), items.Select(item => item.GetProperty("post").GetProperty("id").GetGuid()));
        Assert.Single(items.Select(item => item.GetProperty("score").GetDouble()).Distinct());
    }

    [Fact]
    public async Task Only_the_author_of_a_published_post_can_ask_for_its_matches()
    {
        await SeedCatalogAsync();
        var (owner, _) = await MemberAsync("owner");
        var published = await PostAsync(owner, "offer", "gardening", "Balcony gardening", null);
        var draft = await PostAsync(owner, "offer", "gardening", "Balcony herbs", null, publish: false);
        var (stranger, _) = await MemberAsync("stranger");

        var foreign = await stranger.Client.GetAsync($"/api/v1/matches?postId={published}");
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal("matches.post_not_found", await CodeAsync(foreign));

        var unpublished = await owner.Client.GetAsync($"/api/v1/matches?postId={draft}");
        Assert.Equal(HttpStatusCode.Conflict, unpublished.StatusCode);
        Assert.Equal("matches.post_not_published", await CodeAsync(unpublished));

        var missing = await owner.Client.GetAsync("/api/v1/matches");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missing.StatusCode);
        Assert.Equal("matches.post_required", await CodeAsync(missing));

        foreach (var limit in new[] { 0, 21 })
        {
            var invalid = await owner.Client.GetAsync($"/api/v1/matches?postId={published}&limit={limit}");
            Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
            Assert.Equal("matches.limit_invalid", await CodeAsync(invalid));
        }

        using var visitor = factory.NewSession();
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.Client.GetAsync($"/api/v1/matches?postId={published}")).StatusCode);
    }

    private static List<string?> Codes(JsonElement match) =>
        [.. match.GetProperty("reasons").EnumerateArray().Select(reason => reason.GetProperty("code").GetString())];

    private static List<string?> Strings(JsonElement reason, string property) =>
        [.. reason.GetProperty(property).EnumerateArray().Select(value => value.GetString())];

    private Task SeedCatalogAsync() =>
        factory.WithServiceAsync<SeedResult, DemoDataSeeder>(seeder => seeder.SeedAsync(includeDemoMembers: false));

    private async Task<(ApiSession Session, Guid Id)> MemberAsync(string prefix, params string[] languages)
    {
        var session = factory.NewSession();
        var name = $"Match {prefix}";
        var id = await session.RegisterAsync($"{prefix}-{Guid.NewGuid():N}@example.org", name);
        await session.SetProfileAsync(name, "members", languages);
        return (session, id);
    }

    private static async Task SetFullWeekAsync(ApiSession member)
    {
        string[] days = ["monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday"];
        var response = await member.PutAsync("/api/v1/members/me/availability", new
        {
            timeZoneId = "Europe/Madrid",
            windows = days.Select(day => new { day, start = "09:00", end = "18:00" }),
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<Guid> PostAsync(ApiSession author, string kind, string skill, string title, string? body, bool publish = true)
    {
        var response = await author.PostAsync("/api/v1/posts", new { kind, skill, title, body, sessionMinutes = 60, publish });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();
}
