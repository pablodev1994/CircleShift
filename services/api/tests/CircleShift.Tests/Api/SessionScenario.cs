using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CircleShift.Infrastructure.Seeding;

namespace CircleShift.Tests.Api;

/// <summary>
/// Members, posts and accepted exchanges for session and wallet tests: every
/// member has a full week of availability and the bootstrap credits unless
/// asked otherwise.
/// </summary>
public sealed class SessionScenario(ExchangeApiFactory factory)
{
    private static readonly string[] AllDays = ["monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday"];

    public async Task<Pair> AcceptedPairAsync(string authorZone, string requesterZone, (string Start, string End)? requesterWindow = null)
    {
        var (requester, requesterId) = await MemberAsync("requester", "Tomás Requester");
        await SetAvailabilityAsync(requester, requesterZone, requesterWindow);
        var pair = await AcceptedWithAsync(requester, authorZone);
        return pair with { RequesterId = requesterId };
    }

    /// <summary>A new author with a published offer and a full week, whose invitation from <paramref name="requester"/> is accepted.</summary>
    public async Task<Pair> AcceptedWithAsync(ApiSession requester, string authorZone)
    {
        var (author, authorId, postId) = await AuthorWithPostAsync();
        await SetAvailabilityAsync(author, authorZone);
        var exchangeId = await InviteAsync(requester, postId);
        Assert.Equal(HttpStatusCode.OK, (await author.PostAsync($"/api/v1/exchanges/{exchangeId}/accept", new { version = 1 })).StatusCode);
        return new Pair(author, authorId, requester, Guid.Empty, exchangeId);
    }

    public async Task<(ApiSession Author, Guid AuthorId, Guid PostId)> AuthorWithPostAsync()
    {
        await factory.WithServiceAsync<SeedResult, DemoDataSeeder>(seeder => seeder.SeedAsync(includeDemoMembers: false));
        var (author, authorId) = await MemberAsync("author", "Laura Author");
        var response = await author.PostAsync("/api/v1/posts", new
        {
            kind = "offer",
            skill = "gardening",
            title = $"Balcony gardening {Guid.NewGuid():N}"[..40],
            body = "Pots, soil and watering.",
            sessionMinutes = 60,
            publish = true,
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (author, authorId, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
    }

    public async Task<(ApiSession Session, Guid Id)> MemberAsync(string prefix, string displayName = "Session Member", bool withCredits = true)
    {
        var session = factory.NewSession();
        var id = await session.RegisterAsync($"{prefix}-{Guid.NewGuid():N}@example.org", displayName);
        await session.SetProfileAsync(displayName, "members");
        if (withCredits)
        {
            // Learners need free credits to book; every scenario member starts with the bootstrap grant.
            Assert.Equal(HttpStatusCode.Created, (await session.PostAsync("/api/v1/wallet/bootstrap")).StatusCode);
        }

        return (session, id);
    }

    public static async Task<Guid> InviteAsync(ApiSession requester, Guid postId)
    {
        var response = await requester.PostAsync("/api/v1/exchanges", new { postId });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    public static async Task SetAvailabilityAsync(ApiSession member, string timeZoneId, (string Start, string End)? window = null)
    {
        var (start, end) = window ?? ("00:00", "24:00");
        var response = await member.PutAsync("/api/v1/members/me/availability", new
        {
            timeZoneId,
            windows = AllDays.Select(day => new { day, start, end }),
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>The first UTC quarter hour at least <paramref name="hoursAhead"/> from the API's clock.</summary>
    public DateTimeOffset NextQuarter(int hoursAhead)
    {
        var at = factory.Clock.UtcNow.AddHours(hoursAhead);
        var quarter = TimeSpan.FromMinutes(15).Ticks;
        return new DateTimeOffset((at.UtcTicks + quarter - 1) / quarter * quarter, TimeSpan.Zero);
    }

    public static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();

    public sealed record Pair(ApiSession Author, Guid AuthorId, ApiSession Requester, Guid RequesterId, Guid ExchangeId);
}
