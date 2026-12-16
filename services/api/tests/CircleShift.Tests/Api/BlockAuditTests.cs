using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CircleShift.Infrastructure.Observability;
using CircleShift.Infrastructure.Seeding;

namespace CircleShift.Tests.Api;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TelemetryCollection
{
    // The meter and activity source are process-wide, so tests that count
    // their measurements run alone.
    public const string Name = "Telemetry";
}

/// <summary>
/// Audit of every action two members can take towards each other once they
/// share an exchange: after a block (either way) each one is refused with the
/// same answer for both sides, counted under its surface, logged with ids
/// only, and allowed again when the block is lifted.
/// </summary>
[Collection(TelemetryCollection.Name)]
public sealed class BlockAuditTests(ObservabilityApiFactory factory) : IClassFixture<ObservabilityApiFactory>
{
    private const string Secret = "my door code is 4471";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Every_member_to_member_action_is_refused_after_a_block_and_counted_per_surface(bool authorBlocks)
    {
        var world = await WorldAsync();
        var conversationId = await OpenConversationAsync(world.Requester, world.Chatting);
        using var refusals = new RefusalCounter();

        var (blocker, blockedId) = authorBlocks ? (world.Author, world.RequesterId) : (world.Requester, world.AuthorId);
        Assert.Equal(HttpStatusCode.NoContent, (await blocker.PutAsync($"/api/v1/members/me/blocks/{blockedId}")).StatusCode);

        // Accepting a pending invitation.
        await AssertRefusedAsync(
            await world.Author.PostAsync($"/api/v1/exchanges/{world.Pending}/accept", new { version = 1 }),
            "exchange.unavailable");

        // Slot suggestions (they are built from both members' private weekly windows).
        foreach (var member in world.Both)
        {
            await AssertRefusedAsync(
                await member.Client.GetAsync($"/api/v1/exchanges/{world.Chatting}/slot-suggestions"),
                "exchange.unavailable");
        }

        // Booking a session.
        foreach (var member in world.Both)
        {
            await AssertRefusedAsync(
                await member.PostAsync("/api/v1/sessions", new { exchangeId = world.Chatting, exchangeVersion = 2, start = NextQuarter(30) }),
                "exchange.unavailable");
        }

        // Opening a conversation for an agreed exchange that has none yet, and writing in an open one.
        foreach (var member in world.Both)
        {
            await AssertRefusedAsync(
                await member.PostAsync("/api/v1/conversations", new { exchangeId = world.Quiet }),
                "conversation.unavailable");
            await AssertRefusedAsync(
                await member.PostAsync($"/api/v1/conversations/{conversationId}/messages", new { clientMessageId = Guid.NewGuid(), body = Secret }),
                "conversation.unavailable");
        }

        // A new invitation: the other member's posts are simply not there.
        var invite = await world.Requester.PostAsync("/api/v1/exchanges", new { postId = world.FreshPost });
        Assert.Equal(HttpStatusCode.NotFound, invite.StatusCode);
        Assert.Equal("exchange.post_not_found", await CodeAsync(invite));

        Assert.Equal(1, refusals.Of(CircleShiftTelemetry.Surfaces.ExchangeAccept));
        Assert.Equal(2, refusals.Of(CircleShiftTelemetry.Surfaces.ExchangeSlots));
        Assert.Equal(2, refusals.Of(CircleShiftTelemetry.Surfaces.SessionBook));
        Assert.Equal(2, refusals.Of(CircleShiftTelemetry.Surfaces.ConversationOpen));
        Assert.Equal(2, refusals.Of(CircleShiftTelemetry.Surfaces.ConversationSend));

        // Lifting the block restores every action.
        Assert.Equal(HttpStatusCode.NoContent, (await blocker.DeleteAsync($"/api/v1/members/me/blocks/{blockedId}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await world.Requester.Client.GetAsync($"/api/v1/exchanges/{world.Chatting}/slot-suggestions")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Created,
            (await world.Author.PostAsync($"/api/v1/conversations/{conversationId}/messages", new { clientMessageId = Guid.NewGuid(), body = "Back again" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await world.Author.PostAsync($"/api/v1/exchanges/{world.Pending}/accept", new { version = 1 })).StatusCode);
        Assert.Equal(
            HttpStatusCode.Created,
            (await world.Requester.PostAsync("/api/v1/sessions", new { exchangeId = world.Chatting, exchangeVersion = 2, start = NextQuarter(30) })).StatusCode);
    }

    [Fact]
    public async Task Logs_and_traces_of_messaging_name_ids_and_outcomes_never_the_text()
    {
        var world = await WorldAsync();
        var conversationId = await OpenConversationAsync(world.Requester, world.Chatting);
        var spans = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == CircleShiftTelemetry.Name,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Enqueue,
        };
        ActivitySource.AddActivityListener(listener);

        var deliveryId = Guid.NewGuid();
        Assert.Equal(
            HttpStatusCode.Created,
            (await world.Requester.PostAsync($"/api/v1/conversations/{conversationId}/messages", new { clientMessageId = deliveryId, body = Secret })).StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await world.Requester.PostAsync($"/api/v1/conversations/{conversationId}/messages", new { clientMessageId = deliveryId, body = Secret })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await world.Author.PutAsync($"/api/v1/members/me/blocks/{world.RequesterId}")).StatusCode);
        await AssertRefusedAsync(
            await world.Requester.PostAsync($"/api/v1/conversations/{conversationId}/messages", new { clientMessageId = Guid.NewGuid(), body = Secret + " again" }),
            "conversation.unavailable");

        var mine = spans.Where(span => Equals(span.GetTagItem("circleshift.conversation_id"), conversationId)).ToList();
        Assert.Equal(3, mine.Count);
        Assert.All(mine, span => Assert.Equal("conversation.send", span.OperationName));
        Assert.Equal([false, true], mine.Take(2).Select(span => (bool)span.GetTagItem("circleshift.message.replayed")!));
        Assert.Equal(ActivityStatusCode.Error, mine[2].Status);
        Assert.Equal("conversation.unavailable", mine[2].StatusDescription);
        Assert.DoesNotContain(mine.SelectMany(span => span.TagObjects), tag => tag.Value?.ToString()?.Contains("4471") == true);

        var lines = factory.Logs.Lines.ToList();
        Assert.Contains(lines, line => line.Contains($"stored message 1 in conversation {conversationId}"));
        Assert.Contains(lines, line => line.Contains($"Block refused conversation.send on {conversationId}"));
        Assert.DoesNotContain(lines, line => line.Contains("4471") || line.Contains("door code"));
    }

    private static async Task AssertRefusedAsync(HttpResponseMessage response, string code)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(code, body.GetProperty("code").GetString());
        // Neither side learns who blocked whom.
        Assert.DoesNotContain("block", body.GetProperty("message").GetString()!, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();

    private static DateTimeOffset NextQuarter(int hoursAhead)
    {
        var at = DateTimeOffset.UtcNow.AddHours(hoursAhead);
        var quarter = TimeSpan.FromMinutes(15).Ticks;
        return new DateTimeOffset((at.UtcTicks + quarter - 1) / quarter * quarter, TimeSpan.Zero);
    }

    /// <summary>
    /// An author with four published offers and a requester with credits, both
    /// available all week: two accepted exchanges (one to chat in, one quiet),
    /// one pending invitation and one post nobody has asked about yet.
    /// </summary>
    private async Task<World> WorldAsync()
    {
        await factory.WithServiceAsync<SeedResult, DemoDataSeeder>(seeder => seeder.SeedAsync(includeDemoMembers: false));
        var (author, authorId) = await MemberAsync("author", "Laura Author");
        var (requester, requesterId) = await MemberAsync("requester", "Tomás Requester");
        Assert.Equal(HttpStatusCode.Created, (await requester.PostAsync("/api/v1/wallet/bootstrap")).StatusCode);

        var posts = new List<Guid>();
        for (var index = 0; index < 4; index++)
        {
            var response = await author.PostAsync("/api/v1/posts", new
            {
                kind = "offer",
                skill = "gardening",
                title = $"Balcony gardening {index} {Guid.NewGuid():N}"[..40],
                body = "Pots, soil and watering.",
                sessionMinutes = 60,
                publish = true,
            });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            posts.Add((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
        }

        var chatting = await InviteAsync(requester, posts[0]);
        var quiet = await InviteAsync(requester, posts[1]);
        var pending = await InviteAsync(requester, posts[2]);
        foreach (var exchangeId in new[] { chatting, quiet })
        {
            Assert.Equal(HttpStatusCode.OK, (await author.PostAsync($"/api/v1/exchanges/{exchangeId}/accept", new { version = 1 })).StatusCode);
        }

        return new World(author, authorId, requester, requesterId, chatting, quiet, pending, posts[3]);
    }

    private async Task<(ApiSession Session, Guid Id)> MemberAsync(string prefix, string displayName)
    {
        var session = factory.NewSession();
        var id = await session.RegisterAsync($"{prefix}-{Guid.NewGuid():N}@example.org", displayName);
        await session.SetProfileAsync(displayName, "members");
        var days = new[] { "monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday" };
        var availability = await session.PutAsync("/api/v1/members/me/availability", new
        {
            timeZoneId = "Europe/Madrid",
            windows = days.Select(day => new { day, start = "00:00", end = "24:00" }),
        });
        Assert.Equal(HttpStatusCode.OK, availability.StatusCode);
        return (session, id);
    }

    private static async Task<Guid> InviteAsync(ApiSession requester, Guid postId)
    {
        var response = await requester.PostAsync("/api/v1/exchanges", new { postId });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> OpenConversationAsync(ApiSession member, Guid exchangeId)
    {
        var response = await member.PostAsync("/api/v1/conversations", new { exchangeId });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private sealed record World(
        ApiSession Author,
        Guid AuthorId,
        ApiSession Requester,
        Guid RequesterId,
        Guid Chatting,
        Guid Quiet,
        Guid Pending,
        Guid FreshPost)
    {
        public ApiSession[] Both => [Requester, Author];
    }

    /// <summary>Counts <c>circleshift.block.refusals</c> by surface while it is alive.</summary>
    private sealed class RefusalCounter : IDisposable
    {
        private readonly MeterListener listener = new();
        private readonly ConcurrentDictionary<string, long> counts = new();

        public RefusalCounter()
        {
            listener.InstrumentPublished = (instrument, meterListener) =>
            {
                if (instrument.Meter.Name == CircleShiftTelemetry.Name && instrument.Name == "circleshift.block.refusals")
                {
                    meterListener.EnableMeasurementEvents(instrument);
                }
            };
            listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
            {
                foreach (var tag in tags)
                {
                    if (tag.Key == "surface" && tag.Value is string surface)
                    {
                        counts.AddOrUpdate(surface, value, (_, total) => total + value);
                    }
                }
            });
            listener.Start();
        }

        public long Of(string surface) => counts.GetValueOrDefault(surface);

        public void Dispose() => listener.Dispose();
    }
}
