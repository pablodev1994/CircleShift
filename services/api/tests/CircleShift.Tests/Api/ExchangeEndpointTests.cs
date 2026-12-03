using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CircleShift.Infrastructure.Seeding;

namespace CircleShift.Tests.Api;

public sealed class ExchangeEndpointTests(ExchangeApiFactory factory) : IClassFixture<ExchangeApiFactory>
{
    [Fact]
    public async Task An_invitation_is_accepted_then_cancelled_with_every_step_audited()
    {
        var (author, authorId, postId) = await AuthorWithPostAsync("offer");
        var (requester, requesterId) = await MemberAsync("requester", "Tomás Requester");

        var invited = await requester.PostAsync("/api/v1/exchanges", new { postId, message = " Tuesdays work for me. " });
        Assert.Equal(HttpStatusCode.Created, invited.StatusCode);
        var proposed = await invited.Content.ReadFromJsonAsync<JsonElement>();
        var exchangeId = proposed.GetProperty("id").GetGuid();
        Assert.Equal($"/api/v1/exchanges/{exchangeId}", invited.Headers.Location?.AbsolutePath);
        Assert.Equal("proposed", proposed.GetProperty("status").GetString());
        Assert.Equal(1, proposed.GetProperty("version").GetInt32());
        Assert.Equal("Tuesdays work for me.", proposed.GetProperty("message").GetString());
        Assert.Equal(authorId, proposed.GetProperty("providerId").GetGuid());
        Assert.Equal(authorId, proposed.GetProperty("recipient").GetProperty("id").GetGuid());
        Assert.Equal(requesterId, proposed.GetProperty("requester").GetProperty("id").GetGuid());
        Assert.Equal(60, proposed.GetProperty("sessionMinutes").GetInt32());
        Assert.Equal(postId, proposed.GetProperty("post").GetProperty("id").GetGuid());
        Assert.Equal(
            TimeSpan.FromDays(7),
            proposed.GetProperty("expiresAt").GetDateTimeOffset() - proposed.GetProperty("createdAt").GetDateTimeOffset());

        // Both sides see it, from their own side.
        Assert.Contains(exchangeId, await ListIdsAsync(author, "role=received"));
        Assert.DoesNotContain(exchangeId, await ListIdsAsync(author, "role=sent"));
        Assert.Contains(exchangeId, await ListIdsAsync(requester, "role=sent&status=proposed"));

        // A second open invitation for the same post is refused.
        var again = await requester.PostAsync("/api/v1/exchanges", new { postId });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("exchange.already_open", await CodeAsync(again));

        // Only the invited member answers.
        var selfAccept = await requester.PostAsync($"/api/v1/exchanges/{exchangeId}/accept", new { version = 1 });
        Assert.Equal(HttpStatusCode.Forbidden, selfAccept.StatusCode);
        Assert.Equal("exchange.not_allowed", await CodeAsync(selfAccept));

        var accepted = await author.PostAsync($"/api/v1/exchanges/{exchangeId}/accept", new { version = 1 });
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        var acceptedBody = await accepted.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("accepted", acceptedBody.GetProperty("status").GetString());
        Assert.Equal(2, acceptedBody.GetProperty("version").GetInt32());
        Assert.NotEqual(JsonValueKind.Null, acceptedBody.GetProperty("respondedAt").ValueKind);

        var twice = await author.PostAsync($"/api/v1/exchanges/{exchangeId}/accept", new { version = 2 });
        Assert.Equal(HttpStatusCode.Conflict, twice.StatusCode);
        Assert.Equal("exchange.invalid_transition", await CodeAsync(twice));

        var stale = await requester.PostAsync($"/api/v1/exchanges/{exchangeId}/cancel", new { version = 1 });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("exchange.stale_version", await CodeAsync(stale));

        var cancelled = await requester.PostAsync($"/api/v1/exchanges/{exchangeId}/cancel", new { version = 2, reason = "Found a closer tutor" });
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        Assert.Equal("cancelled", (await cancelled.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());

        var events = await author.Client.GetFromJsonAsync<JsonElement>($"/api/v1/exchanges/{exchangeId}/events");
        Assert.Equal(
            [(1, (string?)null, "proposed", (Guid?)requesterId, (string?)null), (2, "proposed", "accepted", authorId, null), (3, "accepted", "cancelled", requesterId, "Found a closer tutor")],
            events.EnumerateArray().Select(item => (
                item.GetProperty("version").GetInt32(),
                item.GetProperty("fromStatus").GetString(),
                item.GetProperty("toStatus").GetString()!,
                item.GetProperty("actorId").ValueKind == JsonValueKind.Null ? (Guid?)null : item.GetProperty("actorId").GetGuid(),
                item.GetProperty("reason").GetString())));

        // Once closed, a new invitation for the same post is fine.
        Assert.Equal(HttpStatusCode.Created, (await requester.PostAsync("/api/v1/exchanges", new { postId })).StatusCode);
    }

    [Fact]
    public async Task Outsiders_get_404_for_every_exchange_route()
    {
        var (_, _, postId) = await AuthorWithPostAsync("offer");
        var (requester, _) = await MemberAsync("requester");
        var exchangeId = await InviteAsync(requester, postId);
        var (stranger, _) = await MemberAsync("stranger");

        Assert.Equal(HttpStatusCode.NotFound, (await stranger.Client.GetAsync($"/api/v1/exchanges/{exchangeId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.Client.GetAsync($"/api/v1/exchanges/{exchangeId}/events")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.Client.GetAsync($"/api/v1/exchanges/{exchangeId}/slot-suggestions")).StatusCode);
        foreach (var step in new[] { "accept", "decline", "cancel" })
        {
            var response = await stranger.PostAsync($"/api/v1/exchanges/{exchangeId}/{step}", new { version = 1 });
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("exchange.not_found", await CodeAsync(response));
        }

        Assert.DoesNotContain(exchangeId, await ListIdsAsync(stranger, string.Empty));

        using var visitor = factory.NewSession();
        await visitor.RefreshCsrfAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.Client.GetAsync("/api/v1/exchanges")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.PostAsync("/api/v1/exchanges", new { postId })).StatusCode);
    }

    [Fact]
    public async Task Declining_a_request_post_records_the_reason_and_the_requester_as_provider()
    {
        var (author, _, postId) = await AuthorWithPostAsync("request");
        var (requester, requesterId) = await MemberAsync("teacher");
        var exchangeId = await InviteAsync(requester, postId);

        var detail = await requester.Client.GetFromJsonAsync<JsonElement>($"/api/v1/exchanges/{exchangeId}");
        Assert.Equal(requesterId, detail.GetProperty("providerId").GetGuid());

        var declined = await author.PostAsync($"/api/v1/exchanges/{exchangeId}/decline", new { version = 1, reason = "Already found someone" });
        Assert.Equal(HttpStatusCode.OK, declined.StatusCode);
        Assert.Equal("declined", (await declined.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());

        var withdraw = await requester.PostAsync($"/api/v1/exchanges/{exchangeId}/cancel", new { version = 2 });
        Assert.Equal(HttpStatusCode.Conflict, withdraw.StatusCode);
        Assert.Equal("exchange.invalid_transition", await CodeAsync(withdraw));

        var events = await requester.Client.GetFromJsonAsync<JsonElement>($"/api/v1/exchanges/{exchangeId}/events");
        Assert.Equal("Already found someone", events[1].GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Unanswered_invitations_expire_after_seven_days()
    {
        var (author, _, postId) = await AuthorWithPostAsync("offer");
        var (requester, _) = await MemberAsync("requester");
        var exchangeId = await InviteAsync(requester, postId);

        factory.Clock.Advance(TimeSpan.FromDays(7) + TimeSpan.FromMinutes(1));

        var late = await author.PostAsync($"/api/v1/exchanges/{exchangeId}/accept", new { version = 1 });
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        Assert.Equal("exchange.expired", await CodeAsync(late));

        var detail = await requester.Client.GetFromJsonAsync<JsonElement>($"/api/v1/exchanges/{exchangeId}");
        Assert.Equal("expired", detail.GetProperty("status").GetString());
        Assert.Equal(2, detail.GetProperty("version").GetInt32());

        var events = await author.Client.GetFromJsonAsync<JsonElement>($"/api/v1/exchanges/{exchangeId}/events");
        var expiry = events[1];
        Assert.Equal(JsonValueKind.Null, expiry.GetProperty("actorId").ValueKind);
        Assert.Equal("expired", expiry.GetProperty("toStatus").GetString());
        Assert.Equal(2, events.GetArrayLength());

        // The expired invitation no longer blocks a new one.
        Assert.Contains(exchangeId, await ListIdsAsync(requester, "status=expired"));
        Assert.Equal(HttpStatusCode.Created, (await requester.PostAsync("/api/v1/exchanges", new { postId })).StatusCode);
    }

    [Fact]
    public async Task Invitations_need_a_visible_published_post_by_someone_else_and_no_block()
    {
        var (author, authorId, postId) = await AuthorWithPostAsync("offer");

        var own = await author.PostAsync("/api/v1/exchanges", new { postId });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, own.StatusCode);
        Assert.Equal("exchange.own_post", await CodeAsync(own));

        var draftId = await CreatePostAsync(author, "offer", publish: false);
        var (requester, _) = await MemberAsync("requester");
        var draft = await requester.PostAsync("/api/v1/exchanges", new { postId = draftId });
        Assert.Equal(HttpStatusCode.NotFound, draft.StatusCode);
        Assert.Equal("exchange.post_not_found", await CodeAsync(draft));

        var unknown = await requester.PostAsync("/api/v1/exchanges", new { postId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

        // A hidden requester would be an anonymous invitation.
        using var hidden = factory.NewSession();
        await hidden.RegisterAsync(Email("hidden"), "Hidden Member");
        var anonymous = await hidden.PostAsync("/api/v1/exchanges", new { postId });
        Assert.Equal(HttpStatusCode.Conflict, anonymous.StatusCode);
        Assert.Equal("exchange.profile_hidden", await CodeAsync(anonymous));

        // A block either way makes the post unreachable, without saying why.
        Assert.Equal(HttpStatusCode.NoContent, (await author.PutAsync($"/api/v1/members/me/blocks/{await IdOfAsync(requester)}")).StatusCode);
        var blocked = await requester.PostAsync("/api/v1/exchanges", new { postId });
        Assert.Equal(HttpStatusCode.NotFound, blocked.StatusCode);
        Assert.Equal("exchange.post_not_found", await CodeAsync(blocked));
        Assert.NotEqual(Guid.Empty, authorId);
    }

    [Fact]
    public async Task A_block_after_the_invitation_stops_acceptance()
    {
        var (author, _, postId) = await AuthorWithPostAsync("offer");
        var (requester, requesterId) = await MemberAsync("requester");
        var exchangeId = await InviteAsync(requester, postId);

        Assert.Equal(HttpStatusCode.NoContent, (await requester.PutAsync($"/api/v1/members/me/blocks/{await IdOfAsync(author)}")).StatusCode);

        var accept = await author.PostAsync($"/api/v1/exchanges/{exchangeId}/accept", new { version = 1 });
        Assert.Equal(HttpStatusCode.Conflict, accept.StatusCode);
        Assert.Equal("exchange.unavailable", await CodeAsync(accept));

        // Declining is still possible, so the invitation can be closed.
        Assert.Equal(HttpStatusCode.OK, (await author.PostAsync($"/api/v1/exchanges/{exchangeId}/decline", new { version = 1 })).StatusCode);
        Assert.NotEqual(Guid.Empty, requesterId);
    }

    [Fact]
    public async Task Weekly_availability_round_trips_and_is_validated()
    {
        var (member, _) = await MemberAsync("planner");

        var empty = await member.Client.GetFromJsonAsync<JsonElement>("/api/v1/members/me/availability");
        Assert.Equal("Europe/Madrid", empty.GetProperty("timeZoneId").GetString());
        Assert.Equal(0, empty.GetProperty("windows").GetArrayLength());

        var saved = await member.PutAsync("/api/v1/members/me/availability", new
        {
            timeZoneId = "America/Bogota",
            windows = new[]
            {
                new { day = "Sunday", start = "20:00", end = "24:00" },
                new { day = "monday", start = "18:30", end = "21:00" },
            },
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var week = await saved.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("America/Bogota", week.GetProperty("timeZoneId").GetString());
        Assert.Equal(
            [("monday", "18:30", "21:00"), ("sunday", "20:00", "24:00")],
            week.GetProperty("windows").EnumerateArray().Select(window => (
                window.GetProperty("day").GetString(),
                window.GetProperty("start").GetString(),
                window.GetProperty("end").GetString())));

        // Saving replaces the whole week.
        Assert.Equal(HttpStatusCode.OK, (await member.PutAsync("/api/v1/members/me/availability", new
        {
            timeZoneId = "America/Bogota",
            windows = new[] { new { day = "friday", start = "09:00", end = "10:00" } },
        })).StatusCode);
        var replaced = await member.Client.GetFromJsonAsync<JsonElement>("/api/v1/members/me/availability");
        Assert.Equal("friday", Assert.Single(replaced.GetProperty("windows").EnumerateArray()).GetProperty("day").GetString());

        foreach (var (body, code) in new (object, string)[]
        {
            (new { timeZoneId = "Europe/Madrid", windows = new[] { new { day = "monday", start = "25:00", end = "26:00" } } }, "availability.time_invalid"),
            (new { timeZoneId = "Europe/Madrid", windows = new[] { new { day = "monday", start = "9:00", end = "10:00" } } }, "availability.time_invalid"),
            (new { timeZoneId = "Europe/Madrid", windows = new[] { new { day = "1", start = "09:00", end = "10:00" } } }, "availability.day_invalid"),
            (new { timeZoneId = "Europe/Madrid", windows = new[] { new { day = "monday", start = "09:10", end = "10:00" } } }, "availability.time_invalid"),
            (new { timeZoneId = "Europe/Madrid", windows = new[] { new { day = "monday", start = "10:00", end = "09:00" } } }, "availability.window_empty"),
            (new { timeZoneId = "Central European Standard Time", windows = Array.Empty<object>() }, "time_zone.invalid"),
            (new
            {
                timeZoneId = "Europe/Madrid",
                windows = new[] { new { day = "monday", start = "09:00", end = "11:00" }, new { day = "monday", start = "10:00", end = "12:00" } },
            }, "availability.overlap"),
        })
        {
            var response = await member.PutAsync("/api/v1/members/me/availability", body);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal(code, await CodeAsync(response));
        }

        // Failed saves leave the week as it was.
        var unchanged = await member.Client.GetFromJsonAsync<JsonElement>("/api/v1/members/me/availability");
        Assert.Equal("friday", Assert.Single(unchanged.GetProperty("windows").EnumerateArray()).GetProperty("day").GetString());
    }

    [Fact]
    public async Task Slot_suggestions_come_from_the_shared_availability_in_both_zones()
    {
        var (author, authorId, postId) = await AuthorWithPostAsync("offer");
        var (requester, requesterId) = await MemberAsync("requester");
        var exchangeId = await InviteAsync(requester, postId);

        // Nobody has availability yet: no slots, and the response says why.
        var none = await requester.Client.GetFromJsonAsync<JsonElement>($"/api/v1/exchanges/{exchangeId}/slot-suggestions");
        Assert.Equal(0, none.GetProperty("slots").GetArrayLength());
        Assert.False(none.GetProperty("requester").GetProperty("hasAvailability").GetBoolean());
        Assert.False(none.GetProperty("recipient").GetProperty("hasAvailability").GetBoolean());

        var allDays = new[] { "monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday" };
        await SetAvailabilityAsync(author, "Europe/Madrid", allDays.Select(day => new { day, start = "00:00", end = "24:00" }));
        await SetAvailabilityAsync(requester, "America/Bogota", allDays.Select(day => new { day, start = "12:00", end = "15:00" }));

        var response = await author.Client.GetAsync($"/api/v1/exchanges/{exchangeId}/slot-suggestions?days=7&limit=5");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var suggestions = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(60, suggestions.GetProperty("sessionMinutes").GetInt32());
        Assert.Equal(requesterId, suggestions.GetProperty("requester").GetProperty("memberId").GetGuid());
        Assert.Equal("America/Bogota", suggestions.GetProperty("requester").GetProperty("timeZoneId").GetString());
        Assert.Equal(authorId, suggestions.GetProperty("recipient").GetProperty("memberId").GetGuid());
        Assert.Equal("Europe/Madrid", suggestions.GetProperty("recipient").GetProperty("timeZoneId").GetString());

        var slots = suggestions.GetProperty("slots").EnumerateArray().ToList();
        Assert.Equal(5, slots.Count);
        var notBefore = suggestions.GetProperty("windowStart").GetDateTimeOffset();
        var madrid = TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid");
        foreach (var slot in slots)
        {
            var start = slot.GetProperty("start").GetDateTimeOffset();
            Assert.True(start >= notBefore);
            Assert.Equal(TimeSpan.FromHours(1), slot.GetProperty("end").GetDateTimeOffset() - start);
            Assert.Equal(0, start.Minute % 15);

            // Bogotá is UTC-5 all year; its wall clock is inside 12:00-15:00.
            var bogotaStart = slot.GetProperty("requesterStart").GetDateTimeOffset();
            Assert.Equal(TimeSpan.FromHours(-5), bogotaStart.Offset);
            Assert.Equal(start, bogotaStart);
            Assert.InRange(bogotaStart.TimeOfDay, TimeSpan.FromHours(12), TimeSpan.FromHours(14));

            var madridStart = slot.GetProperty("recipientStart").GetDateTimeOffset();
            Assert.Equal(madrid.GetUtcOffset(start), madridStart.Offset);
            Assert.Equal(start, madridStart);
        }

        // Starts are increasing and never overlap.
        var starts = slots.Select(slot => slot.GetProperty("start").GetDateTimeOffset()).ToList();
        Assert.Equal(starts.Order(), starts);
        Assert.All(starts.Zip(starts.Skip(1)), pair => Assert.True(pair.Second - pair.First >= TimeSpan.FromHours(1)));

        var invalid = await author.Client.GetAsync($"/api/v1/exchanges/{exchangeId}/slot-suggestions?days=29");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        Assert.Equal("exchange.suggestions_invalid", await CodeAsync(invalid));

        // Closed exchanges have nothing to plan.
        Assert.Equal(HttpStatusCode.OK, (await author.PostAsync($"/api/v1/exchanges/{exchangeId}/decline", new { version = 1 })).StatusCode);
        var closed = await author.Client.GetAsync($"/api/v1/exchanges/{exchangeId}/slot-suggestions");
        Assert.Equal(HttpStatusCode.Conflict, closed.StatusCode);
    }

    private async Task<(ApiSession Author, Guid AuthorId, Guid PostId)> AuthorWithPostAsync(string kind)
    {
        await factory.WithServiceAsync<SeedResult, DemoDataSeeder>(seeder => seeder.SeedAsync(includeDemoMembers: false));
        var (author, authorId) = await MemberAsync("author", "Laura Author");
        return (author, authorId, await CreatePostAsync(author, kind, publish: true));
    }

    private async Task<(ApiSession Session, Guid Id)> MemberAsync(string prefix, string displayName = "Exchange Member")
    {
        var session = factory.NewSession();
        var id = await session.RegisterAsync(Email(prefix), displayName);
        await session.SetProfileAsync(displayName, "members");
        return (session, id);
    }

    private static async Task<Guid> CreatePostAsync(ApiSession author, string kind, bool publish)
    {
        var response = await author.PostAsync("/api/v1/posts", new
        {
            kind,
            skill = "gardening",
            title = $"Balcony gardening {Guid.NewGuid():N}"[..40],
            body = "Pots, soil and watering.",
            sessionMinutes = 60,
            publish,
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> InviteAsync(ApiSession requester, Guid postId)
    {
        var response = await requester.PostAsync("/api/v1/exchanges", new { postId });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task SetAvailabilityAsync(ApiSession member, string timeZoneId, IEnumerable<object> windows)
    {
        var response = await member.PutAsync("/api/v1/members/me/availability", new { timeZoneId, windows });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<List<Guid>> ListIdsAsync(ApiSession session, string query)
    {
        var page = await session.Client.GetFromJsonAsync<JsonElement>($"/api/v1/exchanges?{query}");
        return [.. page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid())];
    }

    private static async Task<Guid> IdOfAsync(ApiSession session) => (await session.MeAsync()).GetProperty("id").GetGuid();

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();

    private static string Email(string prefix) => $"{prefix}-{Guid.NewGuid():N}@example.org";
}
