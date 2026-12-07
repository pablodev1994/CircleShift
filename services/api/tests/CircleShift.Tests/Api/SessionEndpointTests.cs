using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CircleShift.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CircleShift.Tests.Api;

public sealed class SessionEndpointTests(ExchangeApiFactory factory) : IClassFixture<ExchangeApiFactory>
{
    private readonly SessionScenario scenario = new(factory);

    [Fact]
    public async Task An_accepted_exchange_is_scheduled_inside_both_weeks_and_both_members_see_it()
    {
        var pair = await scenario.AcceptedPairAsync("Europe/Madrid", "America/Bogota");
        var start = scenario.NextQuarter(hoursAhead: 24);

        var response = await pair.Requester.PostAsync("/api/v1/sessions", new { exchangeId = pair.ExchangeId, exchangeVersion = 2, start });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var session = await response.Content.ReadFromJsonAsync<JsonElement>();
        var sessionId = session.GetProperty("id").GetGuid();
        Assert.Equal($"/api/v1/sessions/{sessionId}", response.Headers.Location?.AbsolutePath);
        Assert.Equal("scheduled", session.GetProperty("status").GetString());
        Assert.Equal(1, session.GetProperty("revision").GetInt32());
        Assert.Equal(start, session.GetProperty("start").GetDateTimeOffset());
        Assert.Equal(start.AddMinutes(60), session.GetProperty("end").GetDateTimeOffset());
        Assert.Equal(60, session.GetProperty("minutes").GetInt32());
        Assert.Equal(pair.RequesterId, session.GetProperty("scheduledById").GetGuid());
        Assert.Equal(0, session.GetProperty("confirmations").GetArrayLength());
        Assert.False(session.GetProperty("confirmedByMe").GetBoolean());

        // The post is an offer, so its author teaches; each side sees the time on their own clock.
        var provider = session.GetProperty("provider");
        var learner = session.GetProperty("learner");
        Assert.Equal(pair.AuthorId, provider.GetProperty("id").GetGuid());
        Assert.Equal(pair.RequesterId, learner.GetProperty("id").GetGuid());
        Assert.Equal("Europe/Madrid", provider.GetProperty("timeZoneId").GetString());
        Assert.Equal("America/Bogota", learner.GetProperty("timeZoneId").GetString());
        Assert.Equal(TimeSpan.FromHours(-5), learner.GetProperty("localStart").GetDateTimeOffset().Offset);
        Assert.Equal(start, learner.GetProperty("localStart").GetDateTimeOffset());
        Assert.Equal(
            TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid").GetUtcOffset(start),
            provider.GetProperty("localStart").GetDateTimeOffset().Offset);

        // The exchange moved on, with the step in its history.
        var exchange = await pair.Author.Client.GetFromJsonAsync<JsonElement>($"/api/v1/exchanges/{pair.ExchangeId}");
        Assert.Equal(("scheduled", 3), (exchange.GetProperty("status").GetString(), exchange.GetProperty("version").GetInt32()));
        var events = await pair.Author.Client.GetFromJsonAsync<JsonElement>($"/api/v1/exchanges/{pair.ExchangeId}/events");
        var last = events.EnumerateArray().Last();
        Assert.Equal(("accepted", "scheduled", pair.RequesterId), (last.GetProperty("fromStatus").GetString(), last.GetProperty("toStatus").GetString(), last.GetProperty("actorId").GetGuid()));

        // Both participants read it; nobody else learns it exists.
        Assert.Equal(HttpStatusCode.OK, (await pair.Author.Client.GetAsync($"/api/v1/sessions/{sessionId}")).StatusCode);
        var mine = await pair.Author.Client.GetFromJsonAsync<JsonElement>($"/api/v1/sessions?exchangeId={pair.ExchangeId}&status=scheduled");
        Assert.Equal(sessionId, Assert.Single(mine.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());

        var (stranger, _) = await scenario.MemberAsync("stranger");
        var hidden = await stranger.Client.GetAsync($"/api/v1/sessions/{sessionId}");
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Equal("session.not_found", await SessionScenario.CodeAsync(hidden));
        Assert.Equal(0, (await stranger.Client.GetFromJsonAsync<JsonElement>("/api/v1/sessions")).GetProperty("total").GetInt32());
        var outsider = await stranger.PostAsync("/api/v1/sessions", new { exchangeId = pair.ExchangeId, exchangeVersion = 3, start = start.AddDays(1) });
        Assert.Equal(HttpStatusCode.NotFound, outsider.StatusCode);
        Assert.Equal("exchange.not_found", await SessionScenario.CodeAsync(outsider));

        // A second booking for the same exchange is refused.
        var again = await pair.Author.PostAsync("/api/v1/sessions", new { exchangeId = pair.ExchangeId, exchangeVersion = 3, start = start.AddDays(1) });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("exchange.invalid_transition", await SessionScenario.CodeAsync(again));
    }

    [Fact]
    public async Task Slots_outside_either_week_or_too_close_or_on_an_old_version_are_refused_without_changes()
    {
        var pair = await scenario.AcceptedPairAsync("Europe/Madrid", "Europe/Madrid", requesterWindow: ("10:00", "12:00"));
        var tomorrow = factory.Clock.UtcNow.Date.AddDays(2);
        var madrid = TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid");
        DateTimeOffset MadridAt(int hour, int minute) => new(tomorrow.AddHours(hour).AddMinutes(minute), madrid.GetUtcOffset(tomorrow.AddHours(hour)));

        foreach (var (body, status, code) in new (object Body, HttpStatusCode Status, string Code)[]
        {
            // 11:30-12:30 Madrid runs past the requester's 12:00.
            (new { exchangeId = pair.ExchangeId, exchangeVersion = 2, start = MadridAt(11, 30) }, HttpStatusCode.Conflict, "session.outside_availability"),
            (new { exchangeId = pair.ExchangeId, exchangeVersion = 2, start = MadridAt(9, 0) }, HttpStatusCode.Conflict, "session.outside_availability"),
            (new { exchangeId = pair.ExchangeId, exchangeVersion = 2, start = MadridAt(10, 10) }, HttpStatusCode.UnprocessableEntity, "session.start_invalid"),
            (new { exchangeId = pair.ExchangeId, exchangeVersion = 2, start = scenario.NextQuarter(hoursAhead: 1) }, HttpStatusCode.UnprocessableEntity, "session.too_soon"),
            (new { exchangeId = pair.ExchangeId, exchangeVersion = 2, start = scenario.NextQuarter(hoursAhead: 24 * 29) }, HttpStatusCode.UnprocessableEntity, "session.too_far"),
            (new { exchangeId = pair.ExchangeId, exchangeVersion = 1, start = MadridAt(10, 0) }, HttpStatusCode.Conflict, "exchange.stale_version"),
        })
        {
            var response = await pair.Requester.PostAsync("/api/v1/sessions", body);
            Assert.Equal(status, response.StatusCode);
            Assert.Equal(code, await SessionScenario.CodeAsync(response));
        }

        var missing = await pair.Requester.PostAsync("/api/v1/sessions", new { exchangeId = pair.ExchangeId, exchangeVersion = 2 });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);

        Assert.Equal(0, (await pair.Requester.Client.GetFromJsonAsync<JsonElement>($"/api/v1/sessions?exchangeId={pair.ExchangeId}")).GetProperty("total").GetInt32());
        var exchange = await pair.Author.Client.GetFromJsonAsync<JsonElement>($"/api/v1/exchanges/{pair.ExchangeId}");
        Assert.Equal(("accepted", 2), (exchange.GetProperty("status").GetString(), exchange.GetProperty("version").GetInt32()));

        // 10:00-11:00 Madrid fits both weeks.
        Assert.Equal(HttpStatusCode.Created, (await pair.Author.PostAsync("/api/v1/sessions", new { exchangeId = pair.ExchangeId, exchangeVersion = 2, start = MadridAt(10, 0) })).StatusCode);
    }

    [Fact]
    public async Task Proposed_exchanges_cannot_be_scheduled()
    {
        var (author, _, postId) = await scenario.AuthorWithPostAsync();
        var (requester, _) = await scenario.MemberAsync("requester");
        await SessionScenario.SetAvailabilityAsync(author, "Europe/Madrid");
        await SessionScenario.SetAvailabilityAsync(requester, "Europe/Madrid");
        var exchangeId = await SessionScenario.InviteAsync(requester, postId);

        var response = await requester.PostAsync("/api/v1/sessions", new { exchangeId, exchangeVersion = 1, start = scenario.NextQuarter(hoursAhead: 24) });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("exchange.invalid_transition", await SessionScenario.CodeAsync(response));
    }

    [Fact]
    public async Task A_member_is_never_booked_twice_at_once_and_cancelling_frees_the_time()
    {
        // One learner with two accepted exchanges, with two different teachers.
        var (learner, learnerId) = await scenario.MemberAsync("learner");
        await SessionScenario.SetAvailabilityAsync(learner, "Europe/Madrid");
        var first = await scenario.AcceptedWithAsync(learner, "Europe/Madrid");
        var second = await scenario.AcceptedWithAsync(learner, "Europe/Madrid");
        var start = scenario.NextQuarter(hoursAhead: 30);

        var booked = await learner.PostAsync("/api/v1/sessions", new { exchangeId = first.ExchangeId, exchangeVersion = 2, start });
        Assert.Equal(HttpStatusCode.Created, booked.StatusCode);

        // Same start, and a start inside the first hour: both clash for the learner.
        foreach (var clashing in new[] { start, start.AddMinutes(45), start.AddMinutes(-45) })
        {
            var response = await second.Author.PostAsync("/api/v1/sessions", new { exchangeId = second.ExchangeId, exchangeVersion = 2, start = clashing });
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("session.conflict", await SessionScenario.CodeAsync(response));
        }

        // Cancelling the first exchange cancels its session and releases the hour.
        var cancelled = await first.Author.PostAsync($"/api/v1/exchanges/{first.ExchangeId}/cancel", new { version = 3, reason = "Moving house" });
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        Assert.Equal("cancelled", (await cancelled.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
        var firstSession = (await booked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var after = await learner.Client.GetFromJsonAsync<JsonElement>($"/api/v1/sessions/{firstSession}");
        Assert.Equal(("cancelled", 2), (after.GetProperty("status").GetString(), after.GetProperty("revision").GetInt32()));
        Assert.NotEqual(JsonValueKind.Null, after.GetProperty("cancelledAt").ValueKind);

        Assert.Equal(
            HttpStatusCode.Created,
            (await second.Author.PostAsync("/api/v1/sessions", new { exchangeId = second.ExchangeId, exchangeVersion = 2, start })).StatusCode);

        // Back-to-back is fine: the next session starts when this one ends.
        var third = await scenario.AcceptedWithAsync(learner, "Europe/Madrid");
        Assert.Equal(
            HttpStatusCode.Created,
            (await learner.PostAsync("/api/v1/sessions", new { exchangeId = third.ExchangeId, exchangeVersion = 2, start = start.AddHours(1) })).StatusCode);

        var bookings = await factory.WithServiceAsync<List<DateTimeOffset>, CircleShiftDbContext>(db =>
            db.SessionBookings.Where(booking => booking.MemberId == learnerId && booking.ReleasedAt == null)
                .OrderBy(booking => booking.StartAt)
                .Select(booking => booking.StartAt)
                .ToListAsync());
        Assert.Equal([start, start.AddHours(1)], bookings);
    }

    [Fact]
    public async Task A_session_that_has_started_cannot_be_cancelled()
    {
        var pair = await scenario.AcceptedPairAsync("Europe/Madrid", "Europe/Madrid");
        var start = scenario.NextQuarter(hoursAhead: 13);
        Assert.Equal(HttpStatusCode.Created, (await pair.Author.PostAsync("/api/v1/sessions", new { exchangeId = pair.ExchangeId, exchangeVersion = 2, start })).StatusCode);

        factory.Clock.Advance(TimeSpan.FromHours(14));

        var late = await pair.Requester.PostAsync($"/api/v1/exchanges/{pair.ExchangeId}/cancel", new { version = 3 });
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        Assert.Equal("session.already_started", await SessionScenario.CodeAsync(late));
        var exchange = await pair.Author.Client.GetFromJsonAsync<JsonElement>($"/api/v1/exchanges/{pair.ExchangeId}");
        Assert.Equal("scheduled", exchange.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Unknown_status_filters_and_bad_paging_are_refused()
    {
        var (member, _) = await scenario.MemberAsync("lister");
        Assert.Equal("sessions.status_invalid", await SessionScenario.CodeAsync(await member.Client.GetAsync("/api/v1/sessions?status=settled")));
        Assert.Equal("sessions.paging_invalid", await SessionScenario.CodeAsync(await member.Client.GetAsync("/api/v1/sessions?limit=51")));
    }
}
