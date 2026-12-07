using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CircleShift.Domain.Credits;
using CircleShift.Infrastructure.Persistence;
using CircleShift.Infrastructure.Seeding;
using CircleShift.Tests.Docs;
using Microsoft.EntityFrameworkCore;

namespace CircleShift.Tests.Api;

/// <summary>
/// Replays the Ana and Ben example of <c>docs/wallet/credits-and-settlement.md</c>
/// through the API: two members teach each other, the wallets after every step
/// must match the documented table, and the ledger is then audited entry by
/// entry (balanced journals, exact settlements, history running totals, wallets
/// plus the community pool adding up to zero).
/// </summary>
public sealed class WalletWalkthroughTests(ExchangeApiFactory factory) : IClassFixture<ExchangeApiFactory>
{
    private const string DocPath = "docs/wallet/credits-and-settlement.md";

    private readonly SessionScenario scenario = new(factory);

    [Fact]
    public async Task Ana_and_Ben_teach_each_other_as_documented()
    {
        var documented = DocTables.Rows(DocPath, "walkthrough");
        var observed = new List<string>();

        await factory.WithServiceAsync<SeedResult, DemoDataSeeder>(seeder => seeder.SeedAsync(includeDemoMembers: false));
        var (ana, anaId) = await scenario.MemberAsync("ana", "Ana Madrid", withCredits: false);
        var (ben, benId) = await scenario.MemberAsync("ben", "Ben Bogotá", withCredits: false);
        await SessionScenario.SetAvailabilityAsync(ana, "Europe/Madrid");
        await SessionScenario.SetAvailabilityAsync(ben, "America/Bogota");
        await RecordAsync(1, "Ana and Ben join");

        Assert.Equal(HttpStatusCode.Created, (await ana.PostAsync("/api/v1/wallet/bootstrap")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await ben.PostAsync("/api/v1/wallet/bootstrap")).StatusCode);
        await RecordAsync(2, "Both claim starting credits");

        var sourdough = await AcceptedExchangeAsync(provider: ana, learner: ben, "home-cooking", "Sourdough from scratch", minutes: 60);
        var sourdoughSession = await BookAsync(ben, sourdough);
        await RecordAsync(3, "Ben books Ana's 60-minute sourdough session");

        factory.Clock.Advance(TimeSpan.FromHours(15));
        await ConfirmBothAsync(sourdoughSession, learner: ben, provider: ana);
        await RecordAsync(4, "Both confirm the sourdough session");

        // Ben has 60 free minutes now: a 90-minute session as a learner is refused and moves nothing.
        var rye = await AcceptedExchangeAsync(provider: ana, learner: ben, "home-cooking", "Rye loaf, long version", minutes: 90);
        var refused = await ben.PostAsync("/api/v1/sessions", new { exchangeId = rye, exchangeVersion = 2, start = scenario.NextQuarter(hoursAhead: 13) });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("credits.insufficient", await SessionScenario.CodeAsync(refused));

        var guitar = await AcceptedExchangeAsync(provider: ben, learner: ana, "guitar-basics", "First chords on guitar", minutes: 90);
        var guitarSession = await BookAsync(ana, guitar);
        await RecordAsync(5, "Ana books Ben's 90-minute guitar session");

        factory.Clock.Advance(TimeSpan.FromHours(15));
        await ConfirmBothAsync(guitarSession, learner: ana, provider: ben);
        await RecordAsync(6, "Both confirm the guitar session");

        Assert.Equal(documented, observed);

        // Audit: every journal for the two members, straight from the ledger tables.
        var journals = await factory.WithServiceAsync<List<CreditJournal>, CircleShiftDbContext>(db => db.CreditJournals
            .Include(journal => journal.Entries)
            .Where(journal => journal.Entries.Any(entry => entry.MemberId == anaId || entry.MemberId == benId))
            .ToListAsync());
        Assert.Equal(4, journals.Count);
        Assert.All(journals, journal => Assert.Equal(0, journal.Entries.Sum(entry => entry.DeltaMinutes)));
        Assert.Equal(2, journals.Count(journal => journal.Kind == CreditJournalKind.BootstrapGrant));

        var settlements = journals.Where(journal => journal.Kind == CreditJournalKind.SessionSettlement)
            .ToDictionary(journal => journal.SessionId!.Value);
        AssertSettlement(settlements[sourdoughSession], learner: benId, provider: anaId, minutes: 60);
        AssertSettlement(settlements[guitarSession], learner: anaId, provider: benId, minutes: 90);

        // Wallets plus the community pool add up to zero.
        Assert.Equal(0, journals.SelectMany(journal => journal.Entries).Sum(entry => entry.DeltaMinutes));

        // Each history is a running total that ends at the wallet balance.
        await AssertHistoryAsync(ana, [("grant", 120, 120), ("earn", 60, 180), ("spend", -90, 90)]);
        await AssertHistoryAsync(ben, [("grant", 120, 120), ("spend", -60, 60), ("earn", 90, 150)]);

        async Task RecordAsync(int step, string what)
        {
            var anaWallet = await WalletAsync(ana);
            var benWallet = await WalletAsync(ben);
            var pool = await factory.WithServiceAsync<int, CircleShiftDbContext>(db => db.CreditEntries
                .Where(entry => entry.PostingType == PostingType.Issue
                    && db.CreditJournals.Any(journal => journal.Id == entry.JournalId && (journal.GranteeId == anaId || journal.GranteeId == benId)))
                .SumAsync(entry => entry.DeltaMinutes));
            observed.Add(string.Join(" | ", step, what, Int(anaWallet, "balance"), Int(anaWallet, "held"), Int(benWallet, "balance"), Int(benWallet, "held"), pool));
        }
    }

    private async Task<Guid> AcceptedExchangeAsync(ApiSession provider, ApiSession learner, string skill, string title, int minutes)
    {
        var post = await provider.PostAsync("/api/v1/posts", new { kind = "offer", skill, title, body = "Bring questions.", sessionMinutes = minutes, publish = true });
        Assert.Equal(HttpStatusCode.Created, post.StatusCode);
        var postId = (await post.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var exchangeId = await SessionScenario.InviteAsync(learner, postId);
        Assert.Equal(HttpStatusCode.OK, (await provider.PostAsync($"/api/v1/exchanges/{exchangeId}/accept", new { version = 1 })).StatusCode);
        return exchangeId;
    }

    private async Task<Guid> BookAsync(ApiSession learner, Guid exchangeId)
    {
        var booked = await learner.PostAsync("/api/v1/sessions", new { exchangeId, exchangeVersion = 2, start = scenario.NextQuarter(hoursAhead: 13) });
        Assert.Equal(HttpStatusCode.Created, booked.StatusCode);
        return (await booked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task ConfirmBothAsync(Guid sessionId, ApiSession learner, ApiSession provider)
    {
        var path = $"/api/v1/sessions/{sessionId}/confirm-completion";
        var first = await learner.PostAsync(path, new { revision = 1 });
        Assert.Equal("confirmed", first.Headers.GetValues("CircleShift-Completion").Single());
        var second = await provider.PostAsync(path, new { revision = 2 });
        Assert.Equal("settled", second.Headers.GetValues("CircleShift-Completion").Single());
    }

    private static void AssertSettlement(CreditJournal journal, Guid learner, Guid provider, int minutes)
    {
        var entries = journal.Entries.OrderBy(entry => entry.DeltaMinutes).Select(entry => (entry.MemberId, entry.PostingType, entry.DeltaMinutes));
        Assert.Equal([(learner, PostingType.Spend, -minutes), (provider, PostingType.Earn, minutes)], entries);
    }

    private static async Task AssertHistoryAsync(ApiSession member, (string Type, int Delta, int After)[] oldestFirst)
    {
        var page = await member.Client.GetFromJsonAsync<JsonElement>("/api/v1/wallet/entries");
        var items = page.GetProperty("items").EnumerateArray()
            .Select(item => (item.GetProperty("postingType").GetString()!, Int(item, "deltaMinutes"), Int(item, "balanceAfter")))
            .Reverse()
            .ToArray();
        Assert.Equal(oldestFirst, items);

        var running = 0;
        foreach (var (_, delta, after) in items)
        {
            running += delta;
            Assert.Equal(running, after);
        }

        Assert.Equal(running, Int(await WalletAsync(member), "balance"));
    }

    private static async Task<JsonElement> WalletAsync(ApiSession member) =>
        await member.Client.GetFromJsonAsync<JsonElement>("/api/v1/wallet");

    private static int Int(JsonElement element, string name) => element.GetProperty(name).GetInt32();
}
