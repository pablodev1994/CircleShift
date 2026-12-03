using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CircleShift.Infrastructure.Posts;
using CircleShift.Infrastructure.Seeding;

namespace CircleShift.Tests.Api;

/// <summary>
/// The ways a post can be changed when it should not be: by someone who is
/// not the author, from a state the lifecycle does not allow, or with a search
/// or cursor that tries to match more than it says.
/// </summary>
public sealed class PostAbuseTests(AccountsApiFactory factory) : IClassFixture<AccountsApiFactory>
{
    [Fact]
    public async Task Nobody_but_the_author_can_edit_publish_or_archive_a_published_post()
    {
        await SeedCatalogAsync();
        var tag = Tag();
        using var author = factory.NewSession();
        await author.RegisterAsync(Email("owner"), "Owner Author");
        await author.SetProfileAsync("Owner Author", "public");
        var postId = await CreateAsync(author, $"Sourdough starter care {tag}", publish: true);

        // The post is on the board, so the attacker can read it and knows the version.
        using var other = factory.NewSession();
        await other.RegisterAsync(Email("other"), "Other Member");
        var seen = await other.Client.GetFromJsonAsync<JsonElement>($"/api/v1/posts/{postId}");
        var version = seen.GetProperty("version").GetInt32();

        var edit = await other.PutAsync($"/api/v1/posts/{postId}", EditBody("Taken over by someone else", version));
        var publish = await other.PostAsync($"/api/v1/posts/{postId}/publish", new { version });
        var archive = await other.PostAsync($"/api/v1/posts/{postId}/archive", new { version });

        foreach (var response in new[] { edit, publish, archive })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("post.not_found", await CodeAsync(response));
        }

        // Someone else's post is not listed among the caller's own either.
        var mine = await other.Client.GetFromJsonAsync<JsonElement>("/api/v1/posts/mine");
        Assert.Equal(0, mine.GetProperty("total").GetInt32());

        var unchanged = await author.Client.GetFromJsonAsync<JsonElement>($"/api/v1/posts/{postId}");
        Assert.Equal($"Sourdough starter care {tag}", unchanged.GetProperty("title").GetString());
        Assert.Equal("published", unchanged.GetProperty("status").GetString());
        Assert.Equal(version, unchanged.GetProperty("version").GetInt32());
        Assert.Equal([postId], Ids(await FeedAsync(other, $"q={tag}")));
    }

    [Fact]
    public async Task An_admin_role_does_not_allow_changing_members_posts()
    {
        await SeedCatalogAsync();
        using var author = factory.NewSession();
        await author.RegisterAsync(Email("member"), "Member Author");
        await author.SetProfileAsync("Member Author", "members");
        var postId = await CreateAsync(author, "Knife sharpening basics", publish: true);

        using var admin = factory.NewSession();
        var adminId = await admin.RegisterAsync(Email("admin"), "Site Admin");
        await factory.MakeFirstAdminAsync(adminId);

        var archive = await admin.PostAsync($"/api/v1/posts/{postId}/archive", new { version = 2 });
        Assert.Equal(HttpStatusCode.NotFound, archive.StatusCode);
        var edit = await admin.PutAsync($"/api/v1/posts/{postId}", EditBody("Edited by an admin", 2));
        Assert.Equal(HttpStatusCode.NotFound, edit.StatusCode);

        var unchanged = await author.Client.GetFromJsonAsync<JsonElement>($"/api/v1/posts/{postId}");
        Assert.Equal("published", unchanged.GetProperty("status").GetString());
        Assert.Equal(2, unchanged.GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task Visitors_cannot_write_even_with_a_csrf_token()
    {
        await SeedCatalogAsync();
        using var author = factory.NewSession();
        await author.RegisterAsync(Email("visitor-target"), "Target Author");
        await author.SetProfileAsync("Target Author", "public");
        var postId = await CreateAsync(author, "Public post for visitors", publish: true);

        using var visitor = factory.NewSession();
        await visitor.RefreshCsrfAsync();
        Assert.Equal(HttpStatusCode.OK, (await visitor.Client.GetAsync($"/api/v1/posts/{postId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.PutAsync($"/api/v1/posts/{postId}", EditBody("Visitor edit", 2))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.PostAsync($"/api/v1/posts/{postId}/archive", new { version = 2 })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.PostAsync($"/api/v1/posts/{postId}/publish", new { version = 2 })).StatusCode);
    }

    [Fact]
    public async Task Publishing_a_published_post_is_a_conflict_that_changes_nothing()
    {
        await SeedCatalogAsync();
        using var author = factory.NewSession();
        await author.RegisterAsync(Email("twice"), "Twice Author");
        await author.SetProfileAsync("Twice Author", "members");
        var postId = await CreateAsync(author, "Tomato seedlings swap", publish: true);
        var before = await author.Client.GetFromJsonAsync<JsonElement>($"/api/v1/posts/{postId}");

        var again = await author.PostAsync($"/api/v1/posts/{postId}/publish", new { version = 2 });

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("post.invalid_transition", await CodeAsync(again));
        var after = await author.Client.GetFromJsonAsync<JsonElement>($"/api/v1/posts/{postId}");
        Assert.Equal(2, after.GetProperty("version").GetInt32());
        Assert.Equal(before.GetProperty("publishedAt").GetDateTimeOffset(), after.GetProperty("publishedAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task An_archived_draft_cannot_be_published_edited_or_archived_again()
    {
        await SeedCatalogAsync();
        using var author = factory.NewSession();
        await author.RegisterAsync(Email("archived"), "Archived Author");
        await author.SetProfileAsync("Archived Author", "members");
        var postId = await CreateAsync(author, "Draft I gave up on");

        Assert.Equal(HttpStatusCode.OK, (await author.PostAsync($"/api/v1/posts/{postId}/archive", new { version = 1 })).StatusCode);

        var publish = await author.PostAsync($"/api/v1/posts/{postId}/publish", new { version = 2 });
        Assert.Equal(HttpStatusCode.Conflict, publish.StatusCode);
        Assert.Equal("post.invalid_transition", await CodeAsync(publish));

        var archive = await author.PostAsync($"/api/v1/posts/{postId}/archive", new { version = 2 });
        Assert.Equal(HttpStatusCode.Conflict, archive.StatusCode);
        Assert.Equal("post.invalid_transition", await CodeAsync(archive));

        var edit = await author.PutAsync($"/api/v1/posts/{postId}", EditBody("Revived draft title", 2));
        Assert.Equal(HttpStatusCode.Conflict, edit.StatusCode);
        Assert.Equal("post.not_editable", await CodeAsync(edit));

        var post = await author.Client.GetFromJsonAsync<JsonElement>($"/api/v1/posts/{postId}");
        Assert.Equal("archived", post.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, post.GetProperty("publishedAt").ValueKind);
        Assert.Equal(2, post.GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task A_stale_publish_is_refused_before_the_transition_is_checked()
    {
        await SeedCatalogAsync();
        using var author = factory.NewSession();
        await author.RegisterAsync(Email("stale-publish"), "Stale Publisher");
        await author.SetProfileAsync("Stale Publisher", "members");
        var postId = await CreateAsync(author, "Two tabs open on this one");

        // Tab A edits; tab B still holds version 1 and tries to publish.
        Assert.Equal(HttpStatusCode.OK, (await author.PutAsync($"/api/v1/posts/{postId}", EditBody("Edited in tab A", 1))).StatusCode);
        var stale = await author.PostAsync($"/api/v1/posts/{postId}/publish", new { version = 1 });

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("post.stale_version", await CodeAsync(stale));
        var post = await author.Client.GetFromJsonAsync<JsonElement>($"/api/v1/posts/{postId}");
        Assert.Equal("draft", post.GetProperty("status").GetString());
        Assert.Equal("Edited in tab A", post.GetProperty("title").GetString());
    }

    [Fact]
    public async Task Publishing_after_hiding_the_profile_is_refused_and_leaves_a_draft()
    {
        await SeedCatalogAsync();
        using var author = factory.NewSession();
        await author.RegisterAsync(Email("rehidden"), "Rehidden Author");
        await author.SetProfileAsync("Rehidden Author", "members");
        var postId = await CreateAsync(author, "Drafted while visible");
        await author.SetProfileAsync("Rehidden Author", "hidden");

        var publish = await author.PostAsync($"/api/v1/posts/{postId}/publish", new { version = 1 });

        Assert.Equal(HttpStatusCode.Conflict, publish.StatusCode);
        Assert.Equal("post.profile_hidden", await CodeAsync(publish));
        var post = await author.Client.GetFromJsonAsync<JsonElement>($"/api/v1/posts/{postId}");
        Assert.Equal("draft", post.GetProperty("status").GetString());
        Assert.Equal(1, post.GetProperty("version").GetInt32());
    }

    [Theory]
    [InlineData("%")]
    [InlineData("_")]
    [InlineData("%%")]
    [InlineData("\\")]
    [InlineData("*")]
    [InlineData("[a-z]")]
    public async Task Wildcard_characters_in_the_search_match_only_themselves(string query)
    {
        await SeedCatalogAsync();
        var tag = Tag();
        using var author = factory.NewSession();
        await author.RegisterAsync(Email("wild"), "Wild Author");
        await author.SetProfileAsync("Wild Author", "public");
        var plain = await CreateAsync(author, $"Plain guitar lesson {tag}", publish: true);
        var literal = await CreateAsync(author, $"Lesson about {query} signs {tag}", publish: true);

        using var visitor = factory.NewSession();

        // Alone, the character finds only the post that contains it…
        var alone = Ids(await FeedAsync(visitor, $"q={Uri.EscapeDataString(query)}&limit=50"));
        Assert.Contains(literal, alone);
        Assert.DoesNotContain(plain, alone);

        // …and combined with the tag it narrows to exactly that post.
        Assert.Equal([literal], Ids(await FeedAsync(visitor, $"q={Uri.EscapeDataString($"{query} signs {tag}")}")));
    }

    [Fact]
    public async Task An_underscore_does_not_stand_for_any_single_character()
    {
        await SeedCatalogAsync();
        var tag = Tag();
        using var author = factory.NewSession();
        await author.RegisterAsync(Email("under"), "Underscore Author");
        await author.SetProfileAsync("Underscore Author", "public");
        var cat = await CreateAsync(author, $"cat care {tag}", publish: true);
        var underscored = await CreateAsync(author, $"c_t care {tag}", publish: true);

        using var visitor = factory.NewSession();

        Assert.Equal([underscored], Ids(await FeedAsync(visitor, $"q={Uri.EscapeDataString($"c_t care {tag}")}")));
        Assert.Equal([cat], Ids(await FeedAsync(visitor, $"q={Uri.EscapeDataString($"cat care {tag}")}")));
        Assert.Empty(Ids(await FeedAsync(visitor, $"q={Uri.EscapeDataString($"c%e {tag}")}")));
    }

    [Fact]
    public async Task Search_finds_text_in_the_description_but_never_drafts_or_archived_posts()
    {
        await SeedCatalogAsync();
        var tag = Tag();
        using var author = factory.NewSession();
        await author.RegisterAsync(Email("body"), "Body Author");
        await author.SetProfileAsync("Body Author", "public");

        var response = await author.PostAsync("/api/v1/posts", new
        {
            kind = "offer",
            skill = "gardening",
            title = "Balcony herbs",
            body = $"Basil, mint and 100% organic soil {tag}.",
            sessionMinutes = 30,
            publish = true,
        });
        var published = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await CreateAsync(author, $"Draft about soil {tag}");
        var archived = await CreateAsync(author, $"Archived soil tips {tag}", publish: true);
        Assert.Equal(HttpStatusCode.OK, (await author.PostAsync($"/api/v1/posts/{archived}/archive", new { version = 2 })).StatusCode);

        using var visitor = factory.NewSession();
        Assert.Equal([published], Ids(await FeedAsync(visitor, $"q={Uri.EscapeDataString($"organic soil {tag}")}")));
        Assert.Equal([published], Ids(await FeedAsync(visitor, $"q={Uri.EscapeDataString(tag)}")));
        Assert.Equal([published], Ids(await FeedAsync(visitor, $"q={Uri.EscapeDataString($"100% ORGANIC")}&limit=50")));

        // Even the author's own drafts and archived posts stay off the board.
        Assert.Equal([published], Ids(await FeedAsync(author, $"q={Uri.EscapeDataString(tag)}")));
    }

    [Fact]
    public async Task Overlong_search_text_returns_422_and_blank_text_lists_everything()
    {
        await SeedCatalogAsync();
        using var visitor = factory.NewSession();

        var tooLong = await visitor.Client.GetAsync($"/api/v1/posts?q={new string('a', PostService.MaxSearchLength + 1)}");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooLong.StatusCode);
        Assert.Equal("posts.query_too_long", await CodeAsync(tooLong));

        // Surrounding spaces are trimmed before the length check.
        var padded = await visitor.Client.GetAsync($"/api/v1/posts?q=%20%20{new string('a', PostService.MaxSearchLength)}%20%20");
        Assert.Equal(HttpStatusCode.OK, padded.StatusCode);

        var blank = await FeedAsync(visitor, "q=%20%20%20&limit=50");
        var unfiltered = await FeedAsync(visitor, "limit=50");
        Assert.Equal(Ids(unfiltered), Ids(blank));
    }

    [Theory]
    [InlineData("0:00000000000000000000000000000000")]
    [InlineData("-5:0f4b1c1e7e4a4a559d0b3a5a2f0c9a11")]
    [InlineData("638000000000000000")]
    [InlineData("638000000000000000:not-a-guid")]
    [InlineData("99999999999999999999:0f4b1c1e7e4a4a559d0b3a5a2f0c9a11")]
    [InlineData("638000000000000000:0f4b1c1e7e4a4a559d0b3a5a2f0c9a11:extra")]
    public async Task Tampered_cursors_return_422(string decoded)
    {
        await SeedCatalogAsync();
        using var visitor = factory.NewSession();
        var cursor = Convert.ToBase64String(Encoding.ASCII.GetBytes(decoded)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        var response = await visitor.Client.GetAsync($"/api/v1/posts?cursor={cursor}");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("posts.cursor_invalid", await CodeAsync(response));
    }

    private Task SeedCatalogAsync() =>
        factory.WithServiceAsync<SeedResult, DemoDataSeeder>(seeder => seeder.SeedAsync(includeDemoMembers: false));

    private static object EditBody(string title, int version) => new
    {
        kind = "offer",
        skill = "gardening",
        title,
        body = "Details.",
        sessionMinutes = 60,
        version,
    };

    private static async Task<Guid> CreateAsync(ApiSession author, string title, bool publish = false)
    {
        var response = await author.PostAsync("/api/v1/posts", new { kind = "offer", skill = "gardening", title, body = "Details.", sessionMinutes = 60, publish });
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
