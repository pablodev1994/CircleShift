using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CircleShift.Infrastructure.Credits;
using CircleShift.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CircleShift.Tests.Api;

public sealed class WalletEndpointTests(ExchangeApiFactory factory) : IClassFixture<ExchangeApiFactory>
{
    private readonly SessionScenario scenario = new(factory);

    [Fact]
    public async Task Both_confirmations_complete_the_session_and_move_its_minutes_once()
    {
        var pair = await scenario.AcceptedPairAsync("Europe/Madrid", "America/Bogota");
        var start = scenario.NextQuarter(hoursAhead: 13);
        var booked = await pair.Requester.PostAsync("/api/v1/sessions", new { exchangeId = pair.ExchangeId, exchangeVersion = 2, start });
        Assert.Equal(HttpStatusCode.Created, booked.StatusCode);
        var sessionId = (await booked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var confirmPath = $"/api/v1/sessions/{sessionId}/confirm-completion";

        // The offer's author teaches, so the requester learns: their hour is held while it is booked.
        var learnerWallet = await WalletAsync(pair.Requester);
        Assert.Equal((120, 60, 60), (Int(learnerWallet, "balance"), Int(learnerWallet, "held"), Int(learnerWallet, "available")));

        var early = await pair.Requester.PostAsync(confirmPath, new { revision = 1 });
        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        Assert.Equal("session.not_finished", await SessionScenario.CodeAsync(early));

        factory.Clock.Advance(TimeSpan.FromHours(15));

        var waiting = Assert.Single((await WalletAsync(pair.Requester)).GetProperty("awaitingConfirmation").EnumerateArray());
        Assert.Equal((sessionId, -60, false, false), (waiting.GetProperty("sessionId").GetGuid(), Int(waiting, "deltaMinutes"), waiting.GetProperty("confirmedByMe").GetBoolean(), waiting.GetProperty("confirmedByOther").GetBoolean()));

        // The learner confirms: recorded, nothing settles yet.
        var first = await pair.Requester.PostAsync(confirmPath, new { revision = 1 });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("confirmed", first.Headers.GetValues("CircleShift-Completion").Single());
        var afterFirst = await first.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(("scheduled", 2, "awaiting_confirmations"), (afterFirst.GetProperty("status").GetString(), Int(afterFirst, "revision"), afterFirst.GetProperty("settlement").GetString()));
        Assert.True(afterFirst.GetProperty("confirmedByMe").GetBoolean());
        Assert.Equal(JsonValueKind.Null, afterFirst.GetProperty("settlementJournal").ValueKind);

        // A retried confirmation, even with the old revision, changes nothing.
        var retry = await pair.Requester.PostAsync(confirmPath, new { revision = 1 });
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal("replayed", retry.Headers.GetValues("CircleShift-Completion").Single());
        Assert.Equal(2, Int(await retry.Content.ReadFromJsonAsync<JsonElement>(), "revision"));

        var (stranger, _) = await scenario.MemberAsync("stranger");
        var outsider = await stranger.PostAsync(confirmPath, new { revision = 2 });
        Assert.Equal(HttpStatusCode.NotFound, outsider.StatusCode);
        Assert.Equal("session.not_found", await SessionScenario.CodeAsync(outsider));

        var stale = await pair.Author.PostAsync(confirmPath, new { revision = 1 });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("session.stale_revision", await SessionScenario.CodeAsync(stale));

        // The provider's confirmation completes the session and settles it in the same request.
        var second = await pair.Author.PostAsync(confirmPath, new { revision = 2 });
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal("settled", second.Headers.GetValues("CircleShift-Completion").Single());
        var completed = await second.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(("completed", 3, "settled"), (completed.GetProperty("status").GetString(), Int(completed, "revision"), completed.GetProperty("settlement").GetString()));
        Assert.Equal(2, completed.GetProperty("confirmations").GetArrayLength());
        var journalId = completed.GetProperty("settlementJournal").GetProperty("journalId").GetGuid();

        var exchange = await pair.Author.Client.GetFromJsonAsync<JsonElement>($"/api/v1/exchanges/{pair.ExchangeId}");
        Assert.Equal(("completed", 4), (exchange.GetProperty("status").GetString(), Int(exchange, "version")));
        var last = (await pair.Requester.Client.GetFromJsonAsync<JsonElement>($"/api/v1/exchanges/{pair.ExchangeId}/events")).EnumerateArray().Last();
        Assert.Equal(("scheduled", "completed", pair.AuthorId), (last.GetProperty("fromStatus").GetString(), last.GetProperty("toStatus").GetString(), last.GetProperty("actorId").GetGuid()));

        learnerWallet = await WalletAsync(pair.Requester);
        Assert.Equal((60, 0, 60, 60, 0), (Int(learnerWallet, "balance"), Int(learnerWallet, "held"), Int(learnerWallet, "available"), Int(learnerWallet, "spent"), Int(learnerWallet, "earned")));
        Assert.Equal(0, learnerWallet.GetProperty("awaitingConfirmation").GetArrayLength());
        var providerWallet = await WalletAsync(pair.Author);
        Assert.Equal((180, 60), (Int(providerWallet, "balance"), Int(providerWallet, "earned")));

        // History, newest first, with the balance after each entry and the other member named.
        var entries = await pair.Requester.Client.GetFromJsonAsync<JsonElement>("/api/v1/wallet/entries");
        Assert.Equal(2, Int(entries, "total"));
        var spend = entries.GetProperty("items")[0];
        Assert.Equal(("session_settlement", "spend", -60, 60), (spend.GetProperty("kind").GetString(), spend.GetProperty("postingType").GetString(), Int(spend, "deltaMinutes"), Int(spend, "balanceAfter")));
        Assert.Equal((journalId, sessionId, pair.ExchangeId), (spend.GetProperty("journalId").GetGuid(), spend.GetProperty("sessionId").GetGuid(), spend.GetProperty("exchangeId").GetGuid()));
        Assert.Equal("Laura Author", spend.GetProperty("counterpart").GetProperty("displayName").GetString());
        var grant = entries.GetProperty("items")[1];
        Assert.Equal(("bootstrap_grant", "grant", 120, 120), (grant.GetProperty("kind").GetString(), grant.GetProperty("postingType").GetString(), Int(grant, "deltaMinutes"), Int(grant, "balanceAfter")));
        Assert.Equal(JsonValueKind.Null, grant.GetProperty("counterpart").ValueKind);

        // Later confirmations and settlement retries never post a second journal.
        var again = await pair.Author.PostAsync(confirmPath, new { revision = 3 });
        Assert.Equal("replayed", again.Headers.GetValues("CircleShift-Completion").Single());
        Assert.False(await factory.WithServiceAsync<bool, SettlementService>(service => service.SettleAsync(sessionId)));
        Assert.Equal(0, await factory.WithServiceAsync<int, SettlementService>(service => service.SettleOutstandingAsync()));
        var journals = await factory.WithServiceAsync<int, CircleShiftDbContext>(db => db.CreditJournals.CountAsync(journal => journal.SessionId == sessionId));
        Assert.Equal(1, journals);
    }

    [Fact]
    public async Task A_learner_cannot_book_more_than_their_free_credits()
    {
        var (learner, _) = await scenario.MemberAsync("broke", withCredits: false);
        await SessionScenario.SetAvailabilityAsync(learner, "Europe/Madrid");
        var first = await scenario.AcceptedWithAsync(learner, "Europe/Madrid");
        var start = scenario.NextQuarter(hoursAhead: 40);

        // No credits yet: refused for whoever books, and the exchange stays accepted.
        var refused = await first.Author.PostAsync("/api/v1/sessions", new { exchangeId = first.ExchangeId, exchangeVersion = 2, start });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("credits.insufficient", await SessionScenario.CodeAsync(refused));
        var exchange = await learner.Client.GetFromJsonAsync<JsonElement>($"/api/v1/exchanges/{first.ExchangeId}");
        Assert.Equal(("accepted", 2), (exchange.GetProperty("status").GetString(), Int(exchange, "version")));

        // 120 starting minutes cover two hour-long sessions, not a third.
        Assert.Equal(HttpStatusCode.Created, (await learner.PostAsync("/api/v1/wallet/bootstrap")).StatusCode);
        var second = await scenario.AcceptedWithAsync(learner, "Europe/Madrid");
        var third = await scenario.AcceptedWithAsync(learner, "Europe/Madrid");
        Assert.Equal(HttpStatusCode.Created, (await learner.PostAsync("/api/v1/sessions", new { exchangeId = first.ExchangeId, exchangeVersion = 2, start })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await learner.PostAsync("/api/v1/sessions", new { exchangeId = second.ExchangeId, exchangeVersion = 2, start = start.AddHours(1) })).StatusCode);
        var tooMany = await learner.PostAsync("/api/v1/sessions", new { exchangeId = third.ExchangeId, exchangeVersion = 2, start = start.AddHours(2) });
        Assert.Equal(HttpStatusCode.Conflict, tooMany.StatusCode);
        Assert.Equal("credits.insufficient", await SessionScenario.CodeAsync(tooMany));

        var wallet = await WalletAsync(learner);
        Assert.Equal((120, 120, 0), (Int(wallet, "balance"), Int(wallet, "held"), Int(wallet, "available")));

        // Cancelling a booked session frees its minutes again; a cancelled session never settles.
        var cancelled = await second.Author.PostAsync($"/api/v1/exchanges/{second.ExchangeId}/cancel", new { version = 3 });
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await learner.PostAsync("/api/v1/sessions", new { exchangeId = third.ExchangeId, exchangeVersion = 2, start = start.AddHours(2) })).StatusCode);

        var sessions = await learner.Client.GetFromJsonAsync<JsonElement>($"/api/v1/sessions?exchangeId={second.ExchangeId}");
        var cancelledSession = Assert.Single(sessions.GetProperty("items").EnumerateArray());
        Assert.Equal(("cancelled", "not_settled"), (cancelledSession.GetProperty("status").GetString(), cancelledSession.GetProperty("settlement").GetString()));
        factory.Clock.Advance(TimeSpan.FromHours(45));
        var late = await learner.PostAsync($"/api/v1/sessions/{cancelledSession.GetProperty("id").GetGuid()}/confirm-completion", new { revision = 2 });
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        Assert.Equal("session.invalid_transition", await SessionScenario.CodeAsync(late));
    }

    [Fact]
    public async Task Bootstrap_credits_are_claimed_once_and_the_history_pages()
    {
        var (member, memberId) = await scenario.MemberAsync("newcomer", withCredits: false);
        var empty = await WalletAsync(member);
        Assert.Equal((0, 120), (Int(empty, "balance"), Int(empty, "bootstrapMinutes")));
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("bootstrap").ValueKind);

        var claimed = await member.PostAsync("/api/v1/wallet/bootstrap");
        Assert.Equal(HttpStatusCode.Created, claimed.StatusCode);
        var wallet = await claimed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((120, 120), (Int(wallet, "balance"), Int(wallet.GetProperty("bootstrap"), "minutes")));

        var again = await member.PostAsync("/api/v1/wallet/bootstrap");
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(120, Int(await again.Content.ReadFromJsonAsync<JsonElement>(), "balance"));
        var grants = await factory.WithServiceAsync<int, CircleShiftDbContext>(db => db.CreditJournals.CountAsync(journal => journal.GranteeId == memberId));
        Assert.Equal(1, grants);

        var page = await member.Client.GetFromJsonAsync<JsonElement>("/api/v1/wallet/entries?limit=1&offset=1");
        Assert.Equal((1, 0), (Int(page, "total"), page.GetProperty("items").GetArrayLength()));
        foreach (var query in new[] { "limit=0", "limit=51", "offset=-1" })
        {
            var response = await member.Client.GetAsync($"/api/v1/wallet/entries?{query}");
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal("wallet.paging_invalid", await SessionScenario.CodeAsync(response));
        }

        // Visitors have no wallet.
        var visitor = factory.NewSession();
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.Client.GetAsync("/api/v1/wallet")).StatusCode);
    }

    private static async Task<JsonElement> WalletAsync(ApiSession member) =>
        await member.Client.GetFromJsonAsync<JsonElement>("/api/v1/wallet");

    private static int Int(JsonElement element, string name) => element.GetProperty(name).GetInt32();
}
