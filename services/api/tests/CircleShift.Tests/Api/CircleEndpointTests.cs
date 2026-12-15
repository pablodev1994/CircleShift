using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using static CircleShift.Tests.Api.ModerationEndpointTests;

namespace CircleShift.Tests.Api;

public sealed class CircleEndpointTests(AccountsApiFactory factory) : IClassFixture<AccountsApiFactory>
{
    // One first admin per database; every test reuses it to grant coordinator roles.
    private static readonly ConditionalWeakTable<AccountsApiFactory, Task<ApiSession>> Admins = new();

    [Fact]
    public async Task Only_coordinators_with_a_visible_profile_host_circles_and_names_are_unique()
    {
        var hosts = await HostsAsync();
        using var member = factory.NewSession();
        await member.RegisterAsync(Email("member"), "Plain Member");

        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsync("/api/v1/circles", NewCircle("Member circle"))).StatusCode);

        using var hidden = factory.NewSession();
        var hiddenId = await hidden.RegisterAsync(Email("hidden"), "Hidden Host");
        await GrantCoordinatorAsync(hosts.Admin, hiddenId);
        var refused = await hidden.PostAsync("/api/v1/circles", NewCircle("Hidden circle"));
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("circle.profile_hidden", await CodeAsync(refused));

        var name = $"Spanish Tables {Guid.NewGuid():N}";
        var created = await hosts.Organizer.PostAsync("/api/v1/circles", NewCircle(name));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var circle = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((name, "languages", "Olga Organizer", 1, "organizer"), (
            circle.GetProperty("name").GetString(),
            circle.GetProperty("topic").GetString(),
            circle.GetProperty("organizerName").GetString(),
            circle.GetProperty("memberCount").GetInt32(),
            circle.GetProperty("myRole").GetString()));

        var duplicate = await hosts.Other.PostAsync("/api/v1/circles", NewCircle("  " + name.ToUpperInvariant() + " "));
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("circle.name_taken", await CodeAsync(duplicate));

        var badTopic = await hosts.Organizer.PostAsync("/api/v1/circles", new { name = "Odd topic circle", topic = "astrology" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badTopic.StatusCode);
        Assert.Equal("circle.topic_invalid", await CodeAsync(badTopic));
    }

    [Fact]
    public async Task Members_join_and_leave_and_only_members_read_the_member_list()
    {
        var hosts = await HostsAsync();
        var circleId = await CreateCircleAsync(hosts.Organizer);

        using var ana = factory.NewSession();
        var anaId = await ana.RegisterAsync(Email("ana"), "Ana Visible");
        await ana.SetProfileAsync("Ana Visible", "members");
        using var quiet = factory.NewSession();
        await quiet.RegisterAsync(Email("quiet"), "Quiet Hidden");
        using var outsider = factory.NewSession();
        await outsider.RegisterAsync(Email("outsider"), "Outside Member");

        var members = $"/api/v1/circles/{circleId}/members";
        var refused = await outsider.Client.GetAsync(members);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal("circle.members_only", await CodeAsync(refused));

        var joined = await ana.PutAsync($"/api/v1/circles/{circleId}/membership");
        Assert.Equal(HttpStatusCode.Created, joined.StatusCode);
        Assert.Equal("member", (await joined.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("myRole").GetString());
        Assert.Equal(HttpStatusCode.OK, (await ana.PutAsync($"/api/v1/circles/{circleId}/membership")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await quiet.PutAsync($"/api/v1/circles/{circleId}/membership")).StatusCode);

        // The hidden profile is counted, not named, even for other members.
        var roster = await ana.Client.GetFromJsonAsync<JsonElement>(members);
        Assert.Equal(
            ["Olga Organizer:organizer", "Ana Visible:member"],
            roster.GetProperty("members").EnumerateArray().Select(entry => $"{entry.GetProperty("displayName").GetString()}:{entry.GetProperty("role").GetString()}"));
        Assert.Equal(1, roster.GetProperty("notListed").GetInt32());

        // A member always sees themselves.
        var quietView = await quiet.Client.GetFromJsonAsync<JsonElement>(members);
        Assert.Contains("Quiet Hidden", quietView.GetProperty("members").EnumerateArray().Select(entry => entry.GetProperty("displayName").GetString()));

        var mine = await ana.Client.GetFromJsonAsync<JsonElement>("/api/v1/circles?mine=true");
        Assert.Contains(circleId, mine.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()));
        Assert.Equal(3, (await ana.Client.GetFromJsonAsync<JsonElement>($"/api/v1/circles/{circleId}")).GetProperty("memberCount").GetInt32());

        Assert.Equal(HttpStatusCode.NoContent, (await ana.DeleteAsync($"/api/v1/circles/{circleId}/membership")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await ana.DeleteAsync($"/api/v1/circles/{circleId}/membership")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ana.Client.GetAsync(members)).StatusCode);
        var after = await ana.Client.GetFromJsonAsync<JsonElement>($"/api/v1/circles/{circleId}");
        Assert.Equal((2, JsonValueKind.Null), (after.GetProperty("memberCount").GetInt32(), after.GetProperty("myRole").ValueKind));
        Assert.DoesNotContain(anaId, (await quiet.Client.GetFromJsonAsync<JsonElement>(members)).GetProperty("members").EnumerateArray().Select(entry => entry.GetProperty("memberId").GetGuid()));

        var organizerLeaves = await hosts.Organizer.DeleteAsync($"/api/v1/circles/{circleId}/membership");
        Assert.Equal(HttpStatusCode.Conflict, organizerLeaves.StatusCode);
        Assert.Equal("circle.organizer_cannot_leave", await CodeAsync(organizerLeaves));
    }

    [Fact]
    public async Task Blocking_the_organizer_either_way_hides_the_circle()
    {
        var hosts = await HostsAsync();
        var circleId = await CreateCircleAsync(hosts.Organizer);
        using var blocked = factory.NewSession();
        var blockedId = await blocked.RegisterAsync(Email("blocked"), "Blocked Member");
        using var blocker = factory.NewSession();
        await blocker.RegisterAsync(Email("blocker"), "Blocker Member");

        Assert.Equal(HttpStatusCode.NoContent, (await hosts.Organizer.PutAsync($"/api/v1/members/me/blocks/{blockedId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await blocker.PutAsync($"/api/v1/members/me/blocks/{hosts.OrganizerId}")).StatusCode);

        foreach (var session in new[] { blocked, blocker })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await session.Client.GetAsync($"/api/v1/circles/{circleId}")).StatusCode);
            var join = await session.PutAsync($"/api/v1/circles/{circleId}/membership");
            Assert.Equal(HttpStatusCode.NotFound, join.StatusCode);
            Assert.Equal("circle.not_found", await CodeAsync(join));
            var list = await session.Client.GetFromJsonAsync<JsonElement>("/api/v1/circles?limit=50");
            Assert.DoesNotContain(circleId, list.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()));
        }
    }

    [Fact]
    public async Task Seats_run_out_at_capacity_and_leaving_the_circle_gives_a_seat_back()
    {
        var hosts = await HostsAsync();
        var circleId = await CreateCircleAsync(hosts.Organizer);
        var start = NextQuarterHour().AddHours(2);
        var newEvent = new { title = "Conversation jam", description = "Bring a topic.", startAt = start, minutes = 60, capacity = 2 };

        using var ana = await MemberOfAsync(circleId, "ana");
        using var ben = await MemberOfAsync(circleId, "ben");
        using var cleo = await MemberOfAsync(circleId, "cleo");
        using var outsider = factory.NewSession();
        await outsider.RegisterAsync(Email("outsider"), "Outside Member");

        Assert.Equal(HttpStatusCode.Forbidden, (await ana.PostAsync($"/api/v1/circles/{circleId}/events", newEvent)).StatusCode);
        var notOrganizer = await hosts.Other.PostAsync($"/api/v1/circles/{circleId}/events", newEvent);
        Assert.Equal(HttpStatusCode.Forbidden, notOrganizer.StatusCode);
        Assert.Equal("circle.not_organizer", await CodeAsync(notOrganizer));
        var offGrid = await hosts.Organizer.PostAsync($"/api/v1/circles/{circleId}/events", newEvent with { startAt = start.AddMinutes(7) });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, offGrid.StatusCode);
        Assert.Equal("event.start_invalid", await CodeAsync(offGrid));

        var scheduled = await hosts.Organizer.PostAsync($"/api/v1/circles/{circleId}/events", newEvent);
        Assert.Equal(HttpStatusCode.Created, scheduled.StatusCode);
        var eventId = (await scheduled.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var seat = $"/api/v1/circle-events/{eventId}/reservation";

        var notMember = await outsider.PutAsync(seat);
        Assert.Equal(HttpStatusCode.Forbidden, notMember.StatusCode);
        Assert.Equal("circle.members_only", await CodeAsync(notMember));

        var first = await ana.PutAsync(seat);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var firstBody = await first.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((true, 1, false), (firstBody.GetProperty("myReservation").GetBoolean(), firstBody.GetProperty("seatsLeft").GetInt32(), firstBody.GetProperty("reservable").GetBoolean()));
        Assert.Equal(HttpStatusCode.OK, (await ana.PutAsync(seat)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await ben.PutAsync(seat)).StatusCode);

        var full = await cleo.PutAsync(seat);
        Assert.Equal(HttpStatusCode.Conflict, full.StatusCode);
        Assert.Equal("event.full", await CodeAsync(full));

        var released = await ben.DeleteAsync(seat);
        Assert.Equal(HttpStatusCode.OK, released.StatusCode);
        Assert.Equal(1, (await released.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reserved").GetInt32());
        Assert.Equal(HttpStatusCode.OK, (await ben.DeleteAsync(seat)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await cleo.PutAsync(seat)).StatusCode);

        // Leaving the circle frees Ana's seat for Ben.
        Assert.Equal(HttpStatusCode.NoContent, (await ana.DeleteAsync($"/api/v1/circles/{circleId}/membership")).StatusCode);
        var view = await ben.Client.GetFromJsonAsync<JsonElement>($"/api/v1/circle-events/{eventId}");
        Assert.Equal((1, 1, true), (view.GetProperty("reserved").GetInt32(), view.GetProperty("seatsLeft").GetInt32(), view.GetProperty("reservable").GetBoolean()));
        Assert.Equal(HttpStatusCode.Created, (await ben.PutAsync(seat)).StatusCode);

        // Events show seat counts only, never who holds the seats.
        var listed = await outsider.Client.GetFromJsonAsync<JsonElement>($"/api/v1/circles/{circleId}/events");
        var item = Assert.Single(listed.EnumerateArray());
        Assert.Equal((2, 0, false), (item.GetProperty("reserved").GetInt32(), item.GetProperty("seatsLeft").GetInt32(), item.GetProperty("isMember").GetBoolean()));
        Assert.Empty((await outsider.Client.GetFromJsonAsync<JsonElement>($"/api/v1/circles/{circleId}/events?when=past")).EnumerateArray());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await outsider.Client.GetAsync($"/api/v1/circles/{circleId}/events?when=soon")).StatusCode);
    }

    [Fact]
    public async Task The_organizer_cancels_with_the_version_they_read_and_seats_close()
    {
        var hosts = await HostsAsync();
        var circleId = await CreateCircleAsync(hosts.Organizer);
        using var ana = await MemberOfAsync(circleId, "ana");
        var scheduled = await hosts.Organizer.PostAsync($"/api/v1/circles/{circleId}/events", new
        {
            title = "Mending evening",
            startAt = NextQuarterHour().AddHours(3),
            minutes = 90,
            capacity = 5,
        });
        var eventId = (await scheduled.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Created, (await ana.PutAsync($"/api/v1/circle-events/{eventId}/reservation")).StatusCode);

        var stale = await hosts.Organizer.PostAsync($"/api/v1/circle-events/{eventId}/cancel", new { version = 1 });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("event.stale_version", await CodeAsync(stale));
        Assert.Equal(HttpStatusCode.Forbidden, (await hosts.Other.PostAsync($"/api/v1/circle-events/{eventId}/cancel", new { version = 2 })).StatusCode);

        var cancelled = await hosts.Organizer.PostAsync($"/api/v1/circle-events/{eventId}/cancel", new { version = 2 });
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        var body = await cancelled.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(("cancelled", 0), (body.GetProperty("status").GetString(), body.GetProperty("seatsLeft").GetInt32()));

        using var ben = await MemberOfAsync(circleId, "ben");
        var refused = await ben.PutAsync($"/api/v1/circle-events/{eventId}/reservation");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("event.cancelled", await CodeAsync(refused));
        Assert.Equal(HttpStatusCode.NotFound, (await ben.Client.GetAsync($"/api/v1/circle-events/{Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    public async Task Community_metrics_are_for_coordinators_and_carry_no_member_ids()
    {
        var hosts = await HostsAsync();
        var circleId = await CreateCircleAsync(hosts.Organizer);
        var scheduled = await hosts.Organizer.PostAsync($"/api/v1/circles/{circleId}/events", new
        {
            title = "Metrics jam",
            startAt = NextQuarterHour().AddHours(2),
            minutes = 60,
            capacity = 10,
        });
        var eventId = (await scheduled.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var memberIds = new List<Guid> { hosts.OrganizerId, hosts.OtherId };
        for (var index = 0; index < 6; index++)
        {
            using var member = factory.NewSession();
            memberIds.Add(await member.RegisterAsync(Email($"m{index}"), $"Metric Member {index}"));
            Assert.Equal(HttpStatusCode.Created, (await member.PutAsync($"/api/v1/circles/{circleId}/membership")).StatusCode);
            Assert.Equal(HttpStatusCode.Created, (await member.PutAsync($"/api/v1/circle-events/{eventId}/reservation")).StatusCode);
        }

        using var plain = factory.NewSession();
        memberIds.Add(await plain.RegisterAsync(Email("plain"), "Plain Member"));
        Assert.Equal(HttpStatusCode.Forbidden, (await plain.Client.GetAsync("/api/v1/metrics/community")).StatusCode);
        var tooMany = await hosts.Organizer.Client.GetAsync("/api/v1/metrics/community?weeks=27");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooMany.StatusCode);
        Assert.Equal("metrics.weeks_invalid", await CodeAsync(tooMany));

        var response = await hosts.Organizer.Client.GetAsync("/api/v1/metrics/community?weeks=4");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.All(memberIds, id => Assert.DoesNotContain(id.ToString(), text, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("Metric Member", text, StringComparison.Ordinal);

        var report = JsonDocument.Parse(text).RootElement;
        Assert.Equal(("community-metrics.v1", 5), (report.GetProperty("policy").GetString(), report.GetProperty("minimumGroupSize").GetInt32()));
        var weeks = report.GetProperty("weeks").EnumerateArray().ToList();
        Assert.Equal(4, weeks.Count);
        var current = weeks[^1];
        Assert.False(current.GetProperty("complete").GetBoolean());
        // Other tests in this class reserve seats too, so at least these six count.
        Assert.True(current.GetProperty("eventReservations").GetInt32() >= 6);
        Assert.True(current.GetProperty("activeMembers").GetInt32() >= 6);
        Assert.Equal(4, report.GetProperty("retention").GetArrayLength());
    }

    private async Task<ApiSession> MemberOfAsync(Guid circleId, string name)
    {
        var session = factory.NewSession();
        await session.RegisterAsync(Email(name), $"{name} member");
        Assert.Equal(HttpStatusCode.Created, (await session.PutAsync($"/api/v1/circles/{circleId}/membership")).StatusCode);
        return session;
    }

    private static async Task<Guid> CreateCircleAsync(ApiSession organizer)
    {
        var created = await organizer.PostAsync("/api/v1/circles", NewCircle($"Circle {Guid.NewGuid():N}"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static object NewCircle(string name) => new { name, topic = "languages", description = "Practise together." };

    private static DateTimeOffset NextQuarterHour()
    {
        var now = DateTimeOffset.UtcNow;
        var floored = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute / 15 * 15, 0, TimeSpan.Zero);
        return floored.AddMinutes(15);
    }

    private async Task<Hosts> HostsAsync()
    {
        var admin = await Admins.GetValue(factory, NewAdminAsync);
        var organizer = factory.NewSession();
        var organizerId = await organizer.RegisterAsync(Email("organizer"), "Olga Organizer");
        await organizer.SetProfileAsync("Olga Organizer", "members");
        var other = factory.NewSession();
        var otherId = await other.RegisterAsync(Email("other"), "Otto Coordinator");
        await other.SetProfileAsync("Otto Coordinator", "members");
        await GrantCoordinatorAsync(admin, organizerId);
        await GrantCoordinatorAsync(admin, otherId);
        return new Hosts(admin, organizer, organizerId, other, otherId);
    }

    private static async Task<ApiSession> NewAdminAsync(AccountsApiFactory factory)
    {
        var admin = factory.NewSession();
        var adminId = await admin.RegisterAsync(Email("admin"), "Admin Person");
        await factory.MakeFirstAdminAsync(adminId);
        return admin;
    }

    private static async Task GrantCoordinatorAsync(ApiSession admin, Guid memberId) =>
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsync($"/api/v1/admin/members/{memberId}/role-grants", new { role = "coordinator" })).StatusCode);

    private sealed record Hosts(ApiSession Admin, ApiSession Organizer, Guid OrganizerId, ApiSession Other, Guid OtherId);
}
