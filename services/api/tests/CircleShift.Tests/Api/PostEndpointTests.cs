using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CircleShift.Infrastructure.Seeding;

namespace CircleShift.Tests.Api;

public sealed class PostEndpointTests(AccountsApiFactory factory) : IClassFixture<AccountsApiFactory>
{
    [Fact]
    public async Task The_skill_catalog_is_open_to_visitors_and_filters_by_category()
    {
        await SeedCatalogAsync();
        using var visitor = factory.NewSession();

        var all = await visitor.Client.GetFromJsonAsync<JsonElement>("/api/v1/skills");
        Assert.Equal(SkillCatalog.Entries.Count, all.GetArrayLength());
        Assert.Equal("languages", all[0].GetProperty("category").GetString());

        var home = await visitor.Client.GetFromJsonAsync<JsonElement>("/api/v1/skills?category=Home");
        Assert.All(home.EnumerateArray(), skill => Assert.Equal("home", skill.GetProperty("category").GetString()));
        Assert.Contains(home.EnumerateArray(), skill => skill.GetProperty("slug").GetString() == "bike-repair");

        var invalid = await visitor.Client.GetAsync("/api/v1/skills?category=cooking");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        Assert.Equal("skills.category_invalid", await CodeAsync(invalid));
    }

    [Fact]
    public async Task A_member_drafts_edits_publishes_and_archives_a_post()
    {
        await SeedCatalogAsync();
        var tag = Tag();
        using var author = factory.NewSession();
        var authorId = await author.RegisterAsync(Email("author"), "Jonas Author");
        await author.SetProfileAsync("Jonas Author", "members");

        var created = await author.PostAsync("/api/v1/posts", new
        {
            kind = "offer",
            skill = "bike-repair",
            title = $"  Brake tune-up {tag} ",
            body = "Bring your bike.\r\nTools provided.",
            sessionMinutes = 45,
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var draft = await created.Content.ReadFromJsonAsync<JsonElement>();
        var postId = draft.GetProperty("id").GetGuid();
        Assert.Equal($"/api/v1/posts/{postId}", created.Headers.Location?.AbsolutePath);
        Assert.Equal("draft", draft.GetProperty("status").GetString());
        Assert.Equal(1, draft.GetProperty("version").GetInt32());
        Assert.Equal($"Brake tune-up {tag}", draft.GetProperty("title").GetString());
        Assert.Equal("Bring your bike.\nTools provided.", draft.GetProperty("body").GetString());
        Assert.Equal(authorId, draft.GetProperty("author").GetProperty("id").GetGuid());
        Assert.Equal("bike-repair", draft.GetProperty("skill").GetProperty("slug").GetString());
        Assert.Equal("home", draft.GetProperty("skill").GetProperty("category").GetString());

        // Drafts stay off the board.
        Assert.Equal(0, (await FeedAsync(author, $"q={tag}")).GetProperty("items").GetArrayLength());

        var edited = await author.PutAsync($"/api/v1/posts/{postId}", new
        {
            kind = "offer",
            skill = "bike-repair",
            title = $"Brake and gear tune-up {tag}",
            body = "Bring your bike.",
            sessionMinutes = 60,
            version = 1,
        });
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        Assert.Equal(2, (await edited.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetInt32());

        var published = await author.PostAsync($"/api/v1/posts/{postId}/publish", new { version = 2 });
        Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        var publishedBody = await published.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("published", publishedBody.GetProperty("status").GetString());
        Assert.Equal(3, publishedBody.GetProperty("version").GetInt32());

        var feed = await FeedAsync(author, $"q={tag}");
        Assert.Equal(postId, Assert.Single(feed.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());

        var archived = await author.PostAsync($"/api/v1/posts/{postId}/archive", new { version = 3 });
        Assert.Equal(HttpStatusCode.OK, archived.StatusCode);
        Assert.Equal("archived", (await archived.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
        Assert.Equal(0, (await FeedAsync(author, $"q={tag}")).GetProperty("items").GetArrayLength());

        // The author still sees it under their own posts.
        var mine = await author.Client.GetFromJsonAsync<JsonElement>("/api/v1/posts/mine?status=archived");
        Assert.Contains(mine.GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetGuid() == postId);
        Assert.Equal(HttpStatusCode.OK, (await author.Client.GetAsync($"/api/v1/posts/{postId}")).StatusCode);

        // Archived is final.
        var again = await author.PostAsync($"/api/v1/posts/{postId}/publish", new { version = 4 });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("post.invalid_transition", await CodeAsync(again));
    }

    [Fact]
    public async Task Stale_versions_get_409_and_change_nothing()
    {
        await SeedCatalogAsync();
        using var author = factory.NewSession();
        await author.RegisterAsync(Email("stale"), "Stale Author");
        var postId = await CreateAsync(author, "Gardening basics in pots");

        var stale = await author.PutAsync($"/api/v1/posts/{postId}", new
        {
            kind = "offer",
            skill = "gardening",
            title = "Overwritten title",
            body = (string?)null,
            sessionMinutes = 30,
            version = 7,
        });

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("post.stale_version", await CodeAsync(stale));
        var unchanged = await author.Client.GetFromJsonAsync<JsonElement>($"/api/v1/posts/{postId}");
        Assert.Equal("Gardening basics in pots", unchanged.GetProperty("title").GetString());
        Assert.Equal(1, unchanged.GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task Other_members_cannot_see_drafts_or_change_someone_elses_post()
    {
        await SeedCatalogAsync();
        using var author = factory.NewSession();
        await author.RegisterAsync(Email("owner"), "Owner Author");
        var postId = await CreateAsync(author, "Owner's private draft");

        using var other = factory.NewSession();
        await other.RegisterAsync(Email("other"), "Other Member");

        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.GetAsync($"/api/v1/posts/{postId}")).StatusCode);
        var edit = await other.PutAsync($"/api/v1/posts/{postId}", new
        {
            kind = "request",
            skill = "gardening",
            title = "Taken over",
            body = (string?)null,
            sessionMinutes = 30,
            version = 1,
        });
        Assert.Equal(HttpStatusCode.NotFound, edit.StatusCode);
        Assert.Equal("post.not_found", await CodeAsync(edit));
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsync($"/api/v1/posts/{postId}/archive", new { version = 1 })).StatusCode);

        var own = await author.Client.GetFromJsonAsync<JsonElement>($"/api/v1/posts/{postId}");
        Assert.Equal("draft", own.GetProperty("status").GetString());
        Assert.Equal("Owner's private draft", own.GetProperty("title").GetString());
    }

    [Fact]
    public async Task Publishing_needs_a_profile_other_members_can_see()
    {
        await SeedCatalogAsync();
        using var author = factory.NewSession();
        await author.RegisterAsync(Email("hidden"), "Hidden Author");

        var direct = await author.PostAsync("/api/v1/posts", new
        {
            kind = "request",
            skill = "react",
            title = "Help with React forms",
            sessionMinutes = 30,
            publish = true,
        });
        Assert.Equal(HttpStatusCode.Conflict, direct.StatusCode);
        Assert.Equal("post.profile_hidden", await CodeAsync(direct));
        var mine = await author.Client.GetFromJsonAsync<JsonElement>("/api/v1/posts/mine");
        Assert.Equal(0, mine.GetProperty("total").GetInt32());

        await author.SetProfileAsync("Hidden Author", "members");
        var published = await author.PostAsync("/api/v1/posts", new
        {
            kind = "request",
            skill = "react",
            title = "Help with React forms",
            sessionMinutes = 30,
            publish = true,
        });
        Assert.Equal(HttpStatusCode.Created, published.StatusCode);
        Assert.Equal("published", (await published.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
    }

    [Fact]
    public async Task The_board_follows_author_visibility_and_blocks()
    {
        await SeedCatalogAsync();
        var tag = Tag();
        using var publicAuthor = factory.NewSession();
        var publicId = await publicAuthor.RegisterAsync(Email("pub"), "Public Author");
        await publicAuthor.SetProfileAsync("Public Author", "public");
        var publicPost = await CreateAsync(publicAuthor, $"Public offer {tag}", publish: true);

        using var membersAuthor = factory.NewSession();
        await membersAuthor.RegisterAsync(Email("mem"), "Members Author");
        await membersAuthor.SetProfileAsync("Members Author", "members");
        var membersPost = await CreateAsync(membersAuthor, $"Members offer {tag}", publish: true);

        using var visitor = factory.NewSession();
        var visitorFeed = await FeedAsync(visitor, $"q={tag}");
        Assert.Equal([publicPost], Ids(visitorFeed));
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.Client.GetAsync($"/api/v1/posts/{membersPost}")).StatusCode);

        using var viewer = factory.NewSession();
        await viewer.RegisterAsync(Email("viewer"), "Viewer Member");
        Assert.Equal([membersPost, publicPost], Ids(await FeedAsync(viewer, $"q={tag}")));

        // A block hides the author's posts from the blocker, and the blocker's
        // from the author.
        Assert.Equal(HttpStatusCode.NoContent, (await viewer.PutAsync($"/api/v1/members/me/blocks/{publicId}")).StatusCode);
        Assert.Equal([membersPost], Ids(await FeedAsync(viewer, $"q={tag}")));
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.Client.GetAsync($"/api/v1/posts/{publicPost}")).StatusCode);

        // Hiding the profile takes the author's posts off the board.
        await membersAuthor.SetProfileAsync("Members Author", "hidden");
        Assert.Empty(Ids(await FeedAsync(viewer, $"q={tag}")));
        Assert.Equal(HttpStatusCode.OK, (await membersAuthor.Client.GetAsync($"/api/v1/posts/{membersPost}")).StatusCode);
    }

    [Fact]
    public async Task The_board_filters_by_kind_skill_category_and_text_and_pages_with_a_cursor()
    {
        await SeedCatalogAsync();
        var tag = Tag();
        using var author = factory.NewSession();
        await author.RegisterAsync(Email("pager"), "Pager Author");
        await author.SetProfileAsync("Pager Author", "public");

        var created = new List<Guid>();
        for (var index = 0; index < 5; index++)
        {
            created.Add(await CreateAsync(author, $"Conversation hour {index} {tag}", publish: true, skill: "english-conversation"));
        }

        var request = await CreateAsync(author, $"Need guitar chords {tag}", publish: true, skill: "guitar-basics", kind: "request");

        using var viewer = factory.NewSession();
        Assert.Equal([request], Ids(await FeedAsync(viewer, $"q={tag}&kind=request")));
        Assert.Equal([request], Ids(await FeedAsync(viewer, $"q={tag}&category=creative")));
        Assert.Equal([request], Ids(await FeedAsync(viewer, $"q={tag}&skill=guitar-basics")));
        Assert.Equal([request], Ids(await FeedAsync(viewer, $"q=GUITAR+CHORDS+{tag}")));
        Assert.Empty(Ids(await FeedAsync(viewer, $"q={tag}&skill=bike-repair")));

        // Newest first, two per page, no duplicates or gaps across pages.
        var seen = new List<Guid>();
        string? cursor = null;
        do
        {
            var page = await FeedAsync(viewer, $"q={tag}&kind=offer&limit=2" + (cursor is null ? string.Empty : $"&cursor={cursor}"));
            seen.AddRange(Ids(page));
            cursor = page.GetProperty("nextCursor").GetString();
        }
        while (cursor is not null);

        Assert.Equal(Enumerable.Reverse(created), seen);
    }

    [Theory]
    [InlineData("kind=both", "posts.kind_invalid")]
    [InlineData("category=cooking", "posts.category_invalid")]
    [InlineData("skill=Bike%20Repair", "posts.skill_invalid")]
    [InlineData("cursor=not-a-cursor", "posts.cursor_invalid")]
    [InlineData("limit=0", "posts.paging_invalid")]
    [InlineData("limit=51", "posts.paging_invalid")]
    public async Task Invalid_board_filters_return_422(string query, string code)
    {
        await SeedCatalogAsync();
        using var visitor = factory.NewSession();

        var response = await visitor.Client.GetAsync($"/api/v1/posts?{query}");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(code, await CodeAsync(response));
    }

    [Theory]
    [InlineData("kind", "swap", "post.kind_invalid")]
    [InlineData("skill", "underwater-basket-weaving", "post.skill_unknown")]
    [InlineData("title", "Hey", "post.title_length")]
    [InlineData("sessionMinutes", "50", "post.session_minutes_invalid")]
    public async Task Invalid_posts_return_422_and_are_not_saved(string field, string value, string code)
    {
        await SeedCatalogAsync();
        using var author = factory.NewSession();
        await author.RegisterAsync(Email("invalid"), "Invalid Author");

        var body = new Dictionary<string, object?>
        {
            ["kind"] = "offer",
            ["skill"] = "gardening",
            ["title"] = "Valid title here",
            ["body"] = null,
            ["sessionMinutes"] = 30,
        };
        body[field] = field == "sessionMinutes" ? int.Parse(value, System.Globalization.CultureInfo.InvariantCulture) : value;

        var response = await author.PostAsync("/api/v1/posts", body);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(code, await CodeAsync(response));
        Assert.Equal(0, (await author.Client.GetFromJsonAsync<JsonElement>("/api/v1/posts/mine")).GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Writing_needs_a_signed_in_member_and_a_csrf_token()
    {
        await SeedCatalogAsync();
        using var visitor = factory.NewSession();
        await visitor.RefreshCsrfAsync();
        var anonymous = await visitor.PostAsync("/api/v1/posts", new { kind = "offer", skill = "gardening", title = "Valid title", sessionMinutes = 30 });
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.Client.GetAsync("/api/v1/posts/mine")).StatusCode);

        using var member = factory.NewSession();
        await member.RegisterAsync(Email("csrf"), "Csrf Member");
        member.Client.DefaultRequestHeaders.Remove("X-XSRF-TOKEN");
        var noToken = await member.Client.PostAsJsonAsync("/api/v1/posts", new { kind = "offer", skill = "gardening", title = "Valid title", sessionMinutes = 30 });
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
    }

    private Task SeedCatalogAsync() =>
        factory.WithServiceAsync<SeedResult, DemoDataSeeder>(seeder => seeder.SeedAsync(includeDemoMembers: false));

    private static async Task<Guid> CreateAsync(
        ApiSession author,
        string title,
        bool publish = false,
        string skill = "gardening",
        string kind = "offer")
    {
        var response = await author.PostAsync("/api/v1/posts", new { kind, skill, title, body = "Details.", sessionMinutes = 60, publish });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> FeedAsync(ApiSession session, string query)
    {
        var response = await session.Client.GetAsync($"/api/v1/posts?{query}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static List<Guid> Ids(JsonElement page) =>
        [.. page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid())];

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();

    private static string Email(string prefix) => $"{prefix}-{Guid.NewGuid():N}@example.org";

    private static string Tag() => Guid.NewGuid().ToString("N")[..8];
}
