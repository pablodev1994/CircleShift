using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CircleShift.Application.Abstractions;
using CircleShift.Infrastructure.Seeding;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CircleShift.Tests.Api;

public sealed class ModerationEndpointTests(AccountsApiFactory factory) : IClassFixture<AccountsApiFactory>
{
    [Fact]
    public async Task A_report_opens_a_case_a_moderator_hides_the_post_and_another_moderator_overturns_the_appeal()
    {
        var team = await TeamAsync(factory);
        using var author = factory.NewSession();
        var authorId = await author.RegisterAsync(Email("author"), "Rosa Author");
        await author.SetProfileAsync("Rosa Author", "members");
        var postId = await PublishAsync(author, "Guitar basics, write to rosa@example.org", "Paid lessons only, $20 per hour.");

        using var reporter = factory.NewSession();
        await reporter.RegisterAsync(Email("reporter"), "Ivo Reporter");
        using var second = factory.NewSession();
        await second.RegisterAsync(Email("second"), "Lea Second");

        var first = await reporter.PostAsync("/api/v1/reports", new { targetKind = "post", targetId = postId, reason = "paid_service", note = "Asks for money" });
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var reportId = (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        // Reporting again is idempotent; a second member joins the same case.
        var repeat = await reporter.PostAsync("/api/v1/reports", new { targetKind = "post", targetId = postId, reason = "spam" });
        Assert.Equal(HttpStatusCode.OK, repeat.StatusCode);
        Assert.Equal(reportId, (await repeat.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.Created, (await second.PostAsync("/api/v1/reports", new { targetKind = "post", targetId = postId, reason = "contact_sharing" })).StatusCode);

        // Members cannot open the queue.
        Assert.Equal(HttpStatusCode.Forbidden, (await reporter.Client.GetAsync("/api/v1/moderation/cases")).StatusCode);

        var queue = await team.First.Client.GetFromJsonAsync<JsonElement>("/api/v1/moderation/cases?status=open&limit=50");
        var summary = Assert.Single(queue.GetProperty("items").EnumerateArray(), item => item.GetProperty("targetId").GetGuid() == postId);
        Assert.Equal(2, summary.GetProperty("reportCount").GetInt32());
        Assert.Contains("contact_sharing", Strings(summary.GetProperty("suggestedLabels")));
        var caseId = summary.GetProperty("id").GetGuid();

        var detail = await team.First.Client.GetFromJsonAsync<JsonElement>($"/api/v1/moderation/cases/{caseId}");
        var evidence = detail.GetProperty("evidence").GetString()!;
        Assert.Equal("Guitar basics, write to rosa@example.org\n\nPaid lessons only, $20 per hour.", evidence);
        Assert.Equal("community-rules.v1", detail.GetProperty("policyVersion").GetString());
        Assert.Equal("ok", detail.GetProperty("classifierStatus").GetString());
        Assert.True(detail.GetProperty("canDecide").GetBoolean());
        var suggestions = detail.GetProperty("suggestions").EnumerateArray().ToList();
        Assert.Contains(suggestions, suggestion => suggestion.GetProperty("source").GetString() == "rules-v1"
            && suggestion.GetProperty("label").GetString() == "contact_sharing"
            && Span(evidence, suggestion) == "rosa@example.org");
        Assert.Contains(suggestions, suggestion => suggestion.GetProperty("source").GetString() == "mock-keyword-v1"
            && suggestion.GetProperty("label").GetString() == "paid_service"
            && suggestion.GetProperty("confidence").GetDouble() > 0
            && Span(evidence, suggestion) == "Paid lessons");
        Assert.Equal(["Ivo Reporter", "Lea Second"], detail.GetProperty("reports").EnumerateArray().Select(report => report.GetProperty("reporterName").GetString()));

        // Suggestions decided nothing: the post is still on the board until a moderator acts.
        Assert.Equal(HttpStatusCode.OK, (await reporter.Client.GetAsync($"/api/v1/posts/{postId}")).StatusCode);

        var stale = await team.First.PostAsync($"/api/v1/moderation/cases/{caseId}/decision", new { disposition = "content_hidden", reason = "paid_service", version = 1 });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("moderation.stale_version", await CodeAsync(stale));

        var version = detail.GetProperty("version").GetInt32();
        var decided = await team.First.PostAsync($"/api/v1/moderation/cases/{caseId}/decision", new
        {
            disposition = "content_hidden",
            reason = "paid_service",
            note = "Lessons are offered for money.",
            version,
        });
        Assert.Equal(HttpStatusCode.OK, decided.StatusCode);
        var decidedBody = await decided.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("decided", decidedBody.GetProperty("status").GetString());
        Assert.Equal("content_hidden", decidedBody.GetProperty("decision").GetProperty("disposition").GetString());
        Assert.Equal(team.FirstId, decidedBody.GetProperty("decision").GetProperty("decidedById").GetGuid());

        // Hidden: gone for others, still listed (as hidden) for the author, and not editable.
        Assert.Equal(HttpStatusCode.NotFound, (await reporter.Client.GetAsync($"/api/v1/posts/{postId}")).StatusCode);
        var own = await author.Client.GetFromJsonAsync<JsonElement>($"/api/v1/posts/{postId}");
        Assert.Equal("hidden", own.GetProperty("status").GetString());
        var edit = await author.PutAsync($"/api/v1/posts/{postId}", new
        {
            kind = "offer",
            skill = "gardening",
            title = "Edited after hiding",
            body = (string?)null,
            sessionMinutes = 60,
            version = own.GetProperty("version").GetInt32(),
        });
        Assert.Equal("post.not_editable", await CodeAsync(edit));

        // The author sees the outcome and reason, but not who reported or decided.
        var decisions = await author.Client.GetFromJsonAsync<JsonElement>("/api/v1/members/me/moderation-decisions");
        var mine = Assert.Single(decisions.EnumerateArray());
        Assert.Equal("content_hidden", mine.GetProperty("disposition").GetString());
        Assert.Equal("paid_service", mine.GetProperty("reason").GetString());
        Assert.True(mine.GetProperty("canAppeal").GetBoolean());
        var raw = mine.GetRawText();
        Assert.DoesNotContain("Ivo", raw, StringComparison.Ordinal);
        Assert.DoesNotContain(team.FirstId.ToString(), raw, StringComparison.Ordinal);

        var appeal = await author.PostAsync($"/api/v1/members/me/moderation-decisions/{caseId}/appeal", new { statement = "These are free sessions; the price was a typo." });
        Assert.Equal(HttpStatusCode.Created, appeal.StatusCode);
        var again = await author.PostAsync($"/api/v1/members/me/moderation-decisions/{caseId}/appeal", new { statement = "Appealing a second time." });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("appeal.already_filed", await CodeAsync(again));

        // Nobody else can appeal it.
        var outsider = await reporter.PostAsync($"/api/v1/members/me/moderation-decisions/{caseId}/appeal", new { statement = "I want to appeal this too." });
        Assert.Equal(HttpStatusCode.NotFound, outsider.StatusCode);

        var sameModerator = await team.First.PostAsync($"/api/v1/moderation/cases/{caseId}/appeal/decision", new { outcome = "overturned", note = "Fine." });
        Assert.Equal(HttpStatusCode.Forbidden, sameModerator.StatusCode);
        Assert.Equal("appeal.same_moderator", await CodeAsync(sameModerator));

        var overturned = await team.Second.PostAsync($"/api/v1/moderation/cases/{caseId}/appeal/decision", new { outcome = "overturned", note = "The author fixed the misunderstanding." });
        Assert.Equal(HttpStatusCode.OK, overturned.StatusCode);
        var closed = await overturned.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("closed", closed.GetProperty("status").GetString());
        Assert.Equal("overturned", closed.GetProperty("appeal").GetProperty("status").GetString());

        Assert.Equal(HttpStatusCode.OK, (await reporter.Client.GetAsync($"/api/v1/posts/{postId}")).StatusCode);
        Assert.Equal("published", (await author.Client.GetFromJsonAsync<JsonElement>($"/api/v1/posts/{postId}")).GetProperty("status").GetString());
        var final = Assert.Single((await author.Client.GetFromJsonAsync<JsonElement>("/api/v1/members/me/moderation-decisions")).EnumerateArray());
        Assert.Equal("overturned", final.GetProperty("appeal").GetProperty("status").GetString());
        Assert.False(final.GetProperty("canAppeal").GetBoolean());
        Assert.Equal(authorId, (await author.MeAsync()).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Moderators_never_see_cases_about_themselves_and_cannot_decide_what_they_reported()
    {
        var team = await TeamAsync(factory);
        await team.Second.SetProfileAsync("Second Moderator", "members");

        // A member reports the second moderator's profile.
        using var member = factory.NewSession();
        await member.RegisterAsync(Email("member"), "Plain Member");
        Assert.Equal(HttpStatusCode.Created, (await member.PostAsync("/api/v1/reports", new { targetKind = "profile", targetId = team.SecondId, reason = "harassment" })).StatusCode);

        var hisQueue = await team.Second.Client.GetFromJsonAsync<JsonElement>("/api/v1/moderation/cases?limit=50");
        Assert.DoesNotContain(hisQueue.GetProperty("items").EnumerateArray(), item => item.GetProperty("subjectId").GetGuid() == team.SecondId);
        var caseId = (await team.First.Client.GetFromJsonAsync<JsonElement>("/api/v1/moderation/cases?limit=50"))
            .GetProperty("items").EnumerateArray().Single(item => item.GetProperty("subjectId").GetGuid() == team.SecondId)
            .GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await team.Second.Client.GetAsync($"/api/v1/moderation/cases/{caseId}")).StatusCode);

        // The first moderator also reports it, so the admin decides instead.
        Assert.Equal(HttpStatusCode.Created, (await team.First.PostAsync("/api/v1/reports", new { targetKind = "profile", targetId = team.SecondId, reason = "harassment" })).StatusCode);
        var detail = await team.First.Client.GetFromJsonAsync<JsonElement>($"/api/v1/moderation/cases/{caseId}");
        Assert.False(detail.GetProperty("canDecide").GetBoolean());
        var refused = await team.First.PostAsync($"/api/v1/moderation/cases/{caseId}/decision", new
        {
            disposition = "warning",
            reason = "harassment",
            version = detail.GetProperty("version").GetInt32(),
        });
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal("moderation.conflict_of_interest", await CodeAsync(refused));

        var hiddenProfile = await team.Admin.PostAsync($"/api/v1/moderation/cases/{caseId}/decision", new
        {
            disposition = "content_hidden",
            reason = "harassment",
            version = detail.GetProperty("version").GetInt32(),
        });
        Assert.Equal("moderation.disposition_invalid", await CodeAsync(hiddenProfile));
        var noAction = await team.Admin.PostAsync($"/api/v1/moderation/cases/{caseId}/decision", new
        {
            disposition = "no_action",
            reason = "no_violation",
            version = detail.GetProperty("version").GetInt32(),
        });
        Assert.Equal(HttpStatusCode.OK, noAction.StatusCode);

        // No action leaves nothing to appeal.
        var decision = Assert.Single((await team.Second.Client.GetFromJsonAsync<JsonElement>("/api/v1/members/me/moderation-decisions")).EnumerateArray());
        Assert.False(decision.GetProperty("canAppeal").GetBoolean());
        var appeal = await team.Second.PostAsync($"/api/v1/members/me/moderation-decisions/{caseId}/appeal", new { statement = "Please look again at this." });
        Assert.Equal("appeal.not_appealable", await CodeAsync(appeal));
    }

    [Fact]
    public async Task Members_report_only_what_they_can_see_and_never_themselves()
    {
        await SeedCatalogAsync(factory);
        using var author = factory.NewSession();
        var authorId = await author.RegisterAsync(Email("hidden"), "Hidden Author");
        using var reporter = factory.NewSession();
        await reporter.RegisterAsync(Email("looker"), "Looker");

        // New profiles are hidden, so there is nothing to report yet.
        var hidden = await reporter.PostAsync("/api/v1/reports", new { targetKind = "profile", targetId = authorId, reason = "spam" });
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Equal("report.target_not_found", await CodeAsync(hidden));
        Assert.Equal(HttpStatusCode.NotFound, (await reporter.PostAsync("/api/v1/reports", new { targetKind = "message", targetId = Guid.NewGuid(), reason = "spam" })).StatusCode);

        await author.SetProfileAsync("Hidden Author", "members");
        var self = await author.PostAsync("/api/v1/reports", new { targetKind = "profile", targetId = authorId, reason = "spam" });
        Assert.Equal("report.self", await CodeAsync(self));

        var badKind = await reporter.PostAsync("/api/v1/reports", new { targetKind = "comment", targetId = authorId, reason = "spam" });
        Assert.Equal("report.target_kind_invalid", await CodeAsync(badKind));
        var badReason = await reporter.PostAsync("/api/v1/reports", new { targetKind = "profile", targetId = authorId, reason = "ugly" });
        Assert.Equal("report.reason_invalid", await CodeAsync(badReason));
        var otherWithoutNote = await reporter.PostAsync("/api/v1/reports", new { targetKind = "profile", targetId = authorId, reason = "other" });
        Assert.Equal("report.note_required", await CodeAsync(otherWithoutNote));

        using var visitor = factory.NewSession();
        await visitor.RefreshCsrfAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.PostAsync("/api/v1/reports", new { targetKind = "profile", targetId = authorId, reason = "spam" })).StatusCode);

        var policy = await visitor.Client.GetFromJsonAsync<JsonElement>("/api/v1/moderation/policy");
        Assert.Equal("community-rules.v1", policy.GetProperty("version").GetString());
        Assert.Contains("minor_safety", Strings(policy.GetProperty("reportReasons")));
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<AccountsApiFactory, Task<Team>> Teams = [];

    /// <summary>An admin and two moderators, made once per factory (there is only one first admin).</summary>
    internal static Task<Team> TeamAsync(AccountsApiFactory factory) => Teams.GetValue(factory, NewTeamAsync);

    private static async Task<Team> NewTeamAsync(AccountsApiFactory factory)
    {
        await SeedCatalogAsync(factory);
        var admin = factory.NewSession();
        var adminId = await admin.RegisterAsync(Email("admin"), "Admin Person");
        await factory.MakeFirstAdminAsync(adminId);
        var first = factory.NewSession();
        var firstId = await first.RegisterAsync(Email("mod1"), "First Moderator");
        var second = factory.NewSession();
        var secondId = await second.RegisterAsync(Email("mod2"), "Second Moderator");
        foreach (var moderator in new[] { firstId, secondId })
        {
            var granted = await admin.PostAsync($"/api/v1/admin/members/{moderator}/role-grants", new { role = "moderator" });
            Assert.Equal(HttpStatusCode.Created, granted.StatusCode);
        }

        Assert.Contains("moderation.review", Strings((await first.MeAsync()).GetProperty("permissions")));
        return new Team(admin, first, firstId, second, secondId);
    }

    internal static Task SeedCatalogAsync(AccountsApiFactory factory) =>
        factory.WithServiceAsync<SeedResult, DemoDataSeeder>(seeder => seeder.SeedAsync(includeDemoMembers: false));

    internal static async Task<Guid> PublishAsync(ApiSession author, string title, string body)
    {
        var response = await author.PostAsync("/api/v1/posts", new { kind = "offer", skill = "gardening", title, body, sessionMinutes = 60, publish = true });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    internal static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();

    internal static string Email(string prefix) => $"{prefix}-{Guid.NewGuid():N}@example.org";

    private static string Span(string evidence, JsonElement suggestion) =>
        evidence.Substring(suggestion.GetProperty("start").GetInt32(), suggestion.GetProperty("length").GetInt32());

    private static List<string?> Strings(JsonElement array) => [.. array.EnumerateArray().Select(item => item.GetString())];

    internal sealed record Team(ApiSession Admin, ApiSession First, Guid FirstId, ApiSession Second, Guid SecondId);
}

/// <summary>A suggestion model that is down, and a low daily report limit.</summary>
public sealed class FailingClassifierApiFactory : AccountsApiFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("Moderation:DailyReportLimit", "2");
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IModerationClassifier>();
            services.AddSingleton<IModerationClassifier, DownClassifier>();
        });
    }

    private sealed class DownClassifier : IModerationClassifier
    {
        public string ModelVersion => "down-model-v1";

        public Task<IReadOnlyList<ClassifierLabel>> ClassifyAsync(string evidence, CancellationToken cancellationToken = default) =>
            throw new ModerationUnavailableException("unreachable", "The model is down.");
    }
}

public sealed class ModerationOutageTests(FailingClassifierApiFactory factory) : IClassFixture<FailingClassifierApiFactory>
{
    [Fact]
    public async Task A_model_outage_still_opens_the_case_with_rule_suggestions_and_reporters_have_a_daily_limit()
    {
        var team = await ModerationEndpointTests.TeamAsync(factory);
        using var author = factory.NewSession();
        await author.RegisterAsync(ModerationEndpointTests.Email("author"), "Outage Author");
        await author.SetProfileAsync("Outage Author", "members");
        var first = await ModerationEndpointTests.PublishAsync(author, "Herb garden help", "Text me on +34 600 111 222.");
        var second = await ModerationEndpointTests.PublishAsync(author, "Tomato seedlings", "Ask in the comments.");
        var third = await ModerationEndpointTests.PublishAsync(author, "Compost corner", "Bring a bucket.");

        using var reporter = factory.NewSession();
        await reporter.RegisterAsync(ModerationEndpointTests.Email("reporter"), "Busy Reporter");
        Assert.Equal(HttpStatusCode.Created, (await reporter.PostAsync("/api/v1/reports", new { targetKind = "post", targetId = first, reason = "contact_sharing" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await reporter.PostAsync("/api/v1/reports", new { targetKind = "post", targetId = second, reason = "spam" })).StatusCode);
        var limited = await reporter.PostAsync("/api/v1/reports", new { targetKind = "post", targetId = third, reason = "spam" });
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal("report.limit_reached", await ModerationEndpointTests.CodeAsync(limited));

        // Repeating an existing report is not a new report.
        Assert.Equal(HttpStatusCode.OK, (await reporter.PostAsync("/api/v1/reports", new { targetKind = "post", targetId = first, reason = "contact_sharing" })).StatusCode);

        var caseId = (await team.First.Client.GetFromJsonAsync<JsonElement>("/api/v1/moderation/cases?limit=50"))
            .GetProperty("items").EnumerateArray().Single(item => item.GetProperty("targetId").GetGuid() == first)
            .GetProperty("id").GetGuid();
        var detail = await team.First.Client.GetFromJsonAsync<JsonElement>($"/api/v1/moderation/cases/{caseId}");
        Assert.Equal("unavailable", detail.GetProperty("classifierStatus").GetString());
        var suggestion = Assert.Single(detail.GetProperty("suggestions").EnumerateArray());
        Assert.Equal("rules-v1", suggestion.GetProperty("source").GetString());
        Assert.Equal("contact_sharing", suggestion.GetProperty("label").GetString());
        Assert.Equal(JsonValueKind.Null, suggestion.GetProperty("confidence").ValueKind);
    }
}
