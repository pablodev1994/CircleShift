using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Channels;
using CircleShift.Domain.Messaging;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;

namespace CircleShift.Tests.Api;

/// <summary>Cursor history, read positions, outbox delivery and reconnect catch-up.</summary>
public sealed partial class ConversationEndpointTests
{
    [Fact]
    public async Task History_pages_back_by_sequence_and_catches_up_after_a_cursor()
    {
        var pair = await PairAsync();
        var conversationId = await OpenAsync(pair);
        for (var index = 1; index <= 7; index++)
        {
            var sender = index % 2 == 0 ? pair.Author : pair.Requester;
            Assert.Equal(HttpStatusCode.Created, (await SendAsync(sender, conversationId, Guid.NewGuid(), $"Message {index}")).StatusCode);
        }

        var newest = await HistoryAsync(pair.Author, conversationId, "limit=3");
        Assert.Equal(("5,6,7", true, 7L), newest);
        Assert.Equal(("2,3,4", true, 7L), await HistoryAsync(pair.Author, conversationId, "before=5&limit=3"));
        Assert.Equal(("1", false, 7L), await HistoryAsync(pair.Author, conversationId, "before=2&limit=3"));

        // Catch-up after a reconnect: everything after the last sequence the client saw.
        Assert.Equal(("5,6", true, 7L), await HistoryAsync(pair.Requester, conversationId, "after=4&limit=2"));
        Assert.Equal(("7", false, 7L), await HistoryAsync(pair.Requester, conversationId, "after=6"));
        Assert.Equal(("", false, 7L), await HistoryAsync(pair.Requester, conversationId, "after=7"));
        Assert.Equal(("1,2,3,4,5,6,7", false, 7L), await HistoryAsync(pair.Requester, conversationId, "after=0"));

        var page = await pair.Author.Client.GetFromJsonAsync<JsonElement>($"/api/v1/conversations/{conversationId}/messages?after=0&limit=1");
        var first = page.GetProperty("items")[0];
        Assert.Equal("Message 1", first.GetProperty("body").GetString());
        Assert.Equal(pair.RequesterId, first.GetProperty("senderId").GetGuid());

        foreach (var query in new[] { "after=1&before=5", "after=-1", "before=0", "limit=0", "limit=101" })
        {
            var refused = await pair.Author.Client.GetAsync($"/api/v1/conversations/{conversationId}/messages?{query}");
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
            Assert.StartsWith("messages.", await CodeAsync(refused));
        }

        var (outsider, _) = await MemberAsync("outsider");
        var hidden = await outsider.Client.GetAsync($"/api/v1/conversations/{conversationId}/messages?after=0");
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Equal("conversation.not_found", await CodeAsync(hidden));
        Assert.Equal(HttpStatusCode.NotFound, (await pair.Author.Client.GetAsync($"/api/v1/conversations/{Guid.NewGuid()}/messages")).StatusCode);
    }

    [Fact]
    public async Task Read_positions_only_move_forward_and_stop_at_the_newest_message()
    {
        var pair = await PairAsync();
        var conversationId = await OpenAsync(pair);
        for (var index = 1; index <= 3; index++)
        {
            await SendAsync(pair.Requester, conversationId, Guid.NewGuid(), $"Note {index}");
        }

        var partly = await pair.Author.PutAsync($"/api/v1/conversations/{conversationId}/read", new { sequence = 2 });
        Assert.Equal(HttpStatusCode.OK, partly.StatusCode);
        var view = await partly.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((2L, 1L), (view.GetProperty("lastReadSequence").GetInt64(), view.GetProperty("unread").GetInt64()));

        var beyond = await pair.Author.PutAsync($"/api/v1/conversations/{conversationId}/read", new { sequence = 99 });
        Assert.Equal(3, (await beyond.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("lastReadSequence").GetInt64());

        // An older device reporting late does not move the position back.
        var stale = await pair.Author.PutAsync($"/api/v1/conversations/{conversationId}/read", new { sequence = 1 });
        var unchanged = await stale.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((3L, 0L), (unchanged.GetProperty("lastReadSequence").GetInt64(), unchanged.GetProperty("unread").GetInt64()));

        var negative = await pair.Author.PutAsync($"/api/v1/conversations/{conversationId}/read", new { sequence = -1 });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, negative.StatusCode);
        Assert.Equal("conversation.read_position_invalid", await CodeAsync(negative));
        Assert.Equal(HttpStatusCode.BadRequest, (await pair.Author.PutAsync($"/api/v1/conversations/{conversationId}/read", new { })).StatusCode);

        var (outsider, _) = await MemberAsync("outsider");
        var hidden = await outsider.PutAsync($"/api/v1/conversations/{conversationId}/read", new { sequence = 1 });
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);

        // The requester's own position is untouched by the author's reads.
        var mine = await pair.Requester.Client.GetFromJsonAsync<JsonElement>($"/api/v1/conversations/{conversationId}");
        Assert.Equal(3, mine.GetProperty("lastReadSequence").GetInt64());
    }

    [Fact]
    public async Task Delivered_notices_are_settled_in_the_outbox_and_failed_ones_are_relayed_later()
    {
        var pair = await PairAsync();
        var conversationId = await OpenAsync(pair);

        await using var authorHub = factory.NewHubConnection(pair.AuthorJar);
        var received = Channel.CreateUnbounded<JsonElement>();
        authorHub.On<JsonElement>("MessageCreated", message => received.Writer.TryWrite(message));
        await authorHub.StartAsync();
        await authorHub.InvokeAsync<JsonElement>("JoinConversation", conversationId);

        var delivered = await SentMessageIdAsync(await SendAsync(pair.Requester, conversationId, Guid.NewGuid(), "Straight through"));
        await ReadAsync(received);
        var settled = await factory.OutboxEntryAsync(delivered);
        Assert.Equal(MessageOutboxStatus.Delivered, settled!.Status);
        Assert.Equal(0, settled.Attempts);

        Guid pendingId;
        factory.Notifier.Fail = true;
        try
        {
            pendingId = await SentMessageIdAsync(await SendAsync(pair.Requester, conversationId, Guid.NewGuid(), "Transport hiccup"));
        }
        finally
        {
            factory.Notifier.Fail = false;
        }

        Assert.Equal(MessageOutboxStatus.Pending, (await factory.OutboxEntryAsync(pendingId))!.Status);
        Assert.False(received.Reader.TryRead(out _));

        // The relay announces it once the transport is back; the second round finds nothing more to do.
        var round = await factory.RelayAsync();
        Assert.True(round.Delivered >= 1);
        Assert.Equal(pendingId, (await ReadAsync(received)).GetProperty("id").GetGuid());
        var relayed = await factory.OutboxEntryAsync(pendingId);
        Assert.Equal((MessageOutboxStatus.Delivered, 1), (relayed!.Status, relayed.Attempts));
        Assert.All(factory.Notifier.For(conversationId), entry => Assert.True(entry.AlreadyStored));
        Assert.Equal(2, factory.Notifier.For(conversationId).Count(entry => entry.Notice.MessageId == pendingId));

        await factory.RelayAsync();
        Assert.False(received.Reader.TryRead(out _));
    }

    [Fact]
    public async Task Relay_failures_back_off_and_the_message_stays_in_history()
    {
        var pair = await PairAsync();
        var conversationId = await OpenAsync(pair);

        factory.Notifier.Fail = true;
        try
        {
            var messageId = await SentMessageIdAsync(await SendAsync(pair.Requester, conversationId, Guid.NewGuid(), "Nobody hears this live"));
            await factory.RelayAsync();
            var entry = await factory.OutboxEntryAsync(messageId);
            Assert.Equal((MessageOutboxStatus.Pending, 1, "HttpRequestException"), (entry!.Status, entry.Attempts, entry.LastError));
            Assert.True(entry.NextAttemptAt > DateTimeOffset.UtcNow);
        }
        finally
        {
            factory.Notifier.Fail = false;
        }

        Assert.Equal(("1", false, 1L), await HistoryAsync(pair.Author, conversationId, "after=0"));
    }

    [Fact]
    public async Task Concurrent_hub_retries_with_one_delivery_id_store_one_message()
    {
        var pair = await PairAsync();
        var conversationId = await OpenAsync(pair);
        await using var requesterHub = factory.NewHubConnection(pair.RequesterJar);
        await requesterHub.StartAsync();

        var deliveryId = Guid.NewGuid();
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            requesterHub.InvokeAsync<JsonElement>("SendMessage", conversationId, deliveryId, "Only once, please")));

        Assert.Single(results.Select(result => result.GetProperty("message").GetProperty("id").GetGuid()).Distinct());
        Assert.Equal(1, results.Count(result => !result.GetProperty("replayed").GetBoolean()));
        Assert.Equal(("1", false, 1L), await HistoryAsync(pair.Author, conversationId, "after=0"));
    }

    [Fact]
    public async Task Reconnecting_clients_join_again_and_catch_up_from_history_without_gaps_or_repeats()
    {
        var pair = await PairAsync();
        var conversationId = await OpenAsync(pair);
        await SendAsync(pair.Requester, conversationId, Guid.NewGuid(), "Before you left");

        // The author's device saw message 1, then dropped its connection.
        var dropped = factory.NewHubConnection(pair.AuthorJar);
        await dropped.StartAsync();
        Assert.Equal(1, (await dropped.InvokeAsync<JsonElement>("JoinConversation", conversationId)).GetProperty("lastSequence").GetInt64());
        await dropped.DisposeAsync();

        for (var index = 2; index <= 4; index++)
        {
            await SendAsync(pair.Requester, conversationId, Guid.NewGuid(), $"While you were away {index}");
        }

        // Two of the author's devices reconnect at the same time.
        var devices = new[] { factory.NewHubConnection(pair.AuthorJar), factory.NewHubConnection(pair.AuthorJar) };
        var inboxes = devices.Select(_ => Channel.CreateUnbounded<JsonElement>()).ToArray();
        try
        {
            for (var index = 0; index < devices.Length; index++)
            {
                var inbox = inboxes[index];
                devices[index].On<JsonElement>("MessageCreated", message => inbox.Writer.TryWrite(message));
            }

            await Task.WhenAll(devices.Select(device => device.StartAsync()));
            var joins = await Task.WhenAll(devices.Select(device => device.InvokeAsync<JsonElement>("JoinConversation", conversationId)));
            Assert.All(joins, join => Assert.Equal(4, join.GetProperty("lastSequence").GetInt64()));

            // Each device asks for what follows the last sequence it saw.
            var catchUps = await Task.WhenAll(devices.Select(_ => HistoryAsync(pair.Author, conversationId, "after=1")));
            Assert.All(catchUps, catchUp => Assert.Equal(("2,3,4", false, 4L), catchUp));

            // From here on, live notices continue the same sequence on both devices.
            await SendAsync(pair.Requester, conversationId, Guid.NewGuid(), "Welcome back");
            foreach (var inbox in inboxes)
            {
                Assert.Equal(5, (await ReadAsync(inbox)).GetProperty("sequence").GetInt64());
                Assert.False(inbox.Reader.TryRead(out _));
            }
        }
        finally
        {
            foreach (var device in devices)
            {
                await device.DisposeAsync();
            }
        }

        // A device that never joined cannot subscribe to someone else's thread by guessing.
        var (_, outsiderJar, _) = await JarMemberAsync("outsider");
        await using var outsider = factory.NewHubConnection(outsiderJar);
        await outsider.StartAsync();
        var refused = await Assert.ThrowsAsync<HubException>(() => outsider.InvokeAsync<JsonElement>("JoinConversation", conversationId));
        Assert.Contains("conversation.not_found: ", refused.Message);
    }

    private static Task<HttpResponseMessage> SendAsync(ApiSession session, Guid conversationId, Guid deliveryId, string body) =>
        session.PostAsync($"/api/v1/conversations/{conversationId}/messages", new { clientMessageId = deliveryId, body });

    private static async Task<Guid> SentMessageIdAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetProperty("id").GetGuid();
    }

    /// <summary>The page as ("1,2,3", hasMore, lastSequence), easy to compare.</summary>
    private static async Task<(string Sequences, bool HasMore, long LastSequence)> HistoryAsync(ApiSession session, Guid conversationId, string query)
    {
        var page = await session.Client.GetFromJsonAsync<JsonElement>($"/api/v1/conversations/{conversationId}/messages?{query}");
        return (
            string.Join(',', page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("sequence").GetInt64())),
            page.GetProperty("hasMore").GetBoolean(),
            page.GetProperty("lastSequence").GetInt64());
    }
}
