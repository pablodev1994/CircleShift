using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Channels;
using CircleShift.Infrastructure.Seeding;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;

namespace CircleShift.Tests.Api;

public sealed partial class ConversationEndpointTests(MessagingApiFactory factory) : IClassFixture<MessagingApiFactory>
{
    [Fact]
    public async Task A_conversation_opens_once_the_invitation_is_accepted_and_only_for_its_members()
    {
        var pair = await PairAsync(accept: false);
        var (outsider, _) = await MemberAsync("outsider");

        var early = await pair.Requester.PostAsync("/api/v1/conversations", new { exchangeId = pair.ExchangeId });
        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        Assert.Equal("conversation.exchange_not_agreed", await CodeAsync(early));

        await AcceptAsync(pair);

        var stranger = await outsider.PostAsync("/api/v1/conversations", new { exchangeId = pair.ExchangeId });
        Assert.Equal(HttpStatusCode.NotFound, stranger.StatusCode);
        Assert.Equal("conversation.exchange_not_found", await CodeAsync(stranger));

        var opened = await pair.Requester.PostAsync("/api/v1/conversations", new { exchangeId = pair.ExchangeId });
        Assert.Equal(HttpStatusCode.Created, opened.StatusCode);
        var body = await opened.Content.ReadFromJsonAsync<JsonElement>();
        var conversationId = body.GetProperty("id").GetGuid();
        Assert.Equal($"/api/v1/conversations/{conversationId}", opened.Headers.Location?.AbsolutePath);
        Assert.Equal("accepted", body.GetProperty("exchangeStatus").GetString());
        Assert.True(body.GetProperty("acceptsMessages").GetBoolean());
        Assert.Equal(0, body.GetProperty("lastSequence").GetInt64());
        Assert.Equal(
            [(pair.AuthorId, "Laura Author")],
            body.GetProperty("others").EnumerateArray().Select(other => (other.GetProperty("id").GetGuid(), other.GetProperty("displayName").GetString())));

        // The other member gets the same conversation, seen from their side.
        var again = await pair.Author.PostAsync("/api/v1/conversations", new { exchangeId = pair.ExchangeId });
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var fromAuthor = await again.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(conversationId, fromAuthor.GetProperty("id").GetGuid());
        Assert.Equal(pair.RequesterId, fromAuthor.GetProperty("others")[0].GetProperty("id").GetGuid());

        Assert.Contains(conversationId, await ListIdsAsync(pair.Author));
        Assert.Contains(conversationId, await ListIdsAsync(pair.Requester));
        Assert.DoesNotContain(conversationId, await ListIdsAsync(outsider));
        var hidden = await outsider.Client.GetAsync($"/api/v1/conversations/{conversationId}");
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Equal("conversation.not_found", await CodeAsync(hidden));
    }

    [Fact]
    public async Task Messages_are_stored_before_they_are_announced_and_retries_do_not_post_twice()
    {
        var pair = await PairAsync();
        var conversationId = await OpenAsync(pair);
        var deliveryId = Guid.NewGuid();

        var sent = await pair.Requester.PostAsync($"/api/v1/conversations/{conversationId}/messages", new { clientMessageId = deliveryId, body = " Tuesday at 18:00? " });
        Assert.Equal(HttpStatusCode.Created, sent.StatusCode);
        var first = await sent.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(first.GetProperty("replayed").GetBoolean());
        var message = first.GetProperty("message");
        Assert.Equal(1, message.GetProperty("sequence").GetInt64());
        Assert.Equal("Tuesday at 18:00?", message.GetProperty("body").GetString());
        Assert.Equal(pair.RequesterId, message.GetProperty("senderId").GetGuid());
        Assert.Equal(deliveryId, message.GetProperty("clientMessageId").GetGuid());

        // A retry after a lost response: the stored message comes back, nothing new is stored.
        var retry = await pair.Requester.PostAsync($"/api/v1/conversations/{conversationId}/messages", new { clientMessageId = deliveryId, body = "Tuesday at 18:00?" });
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var replayed = await retry.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(replayed.GetProperty("replayed").GetBoolean());
        Assert.Equal(message.GetProperty("id").GetGuid(), replayed.GetProperty("message").GetProperty("id").GetGuid());

        var reused = await pair.Requester.PostAsync($"/api/v1/conversations/{conversationId}/messages", new { clientMessageId = deliveryId, body = "Wednesday instead" });
        Assert.Equal(HttpStatusCode.Conflict, reused.StatusCode);
        Assert.Equal("message.delivery_id_reused", await CodeAsync(reused));

        // Delivery ids are per sender: the other member may happen to pick the same one.
        var answer = await pair.Author.PostAsync($"/api/v1/conversations/{conversationId}/messages", new { clientMessageId = deliveryId, body = "Works for me." });
        Assert.Equal(HttpStatusCode.Created, answer.StatusCode);
        Assert.Equal(2, (await answer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetProperty("sequence").GetInt64());

        var notices = factory.Notifier.For(conversationId);
        Assert.Equal([1L, 1L, 2L], notices.Select(entry => entry.Notice.Sequence));
        Assert.All(notices, entry => Assert.True(entry.AlreadyStored));
        Assert.All(notices, entry => Assert.Equal(new[] { pair.RequesterId, pair.AuthorId }.Order(), entry.Notice.MemberIds.Order()));

        // Your own messages count as read: replying reads everything before it.
        var mine = await pair.Requester.Client.GetFromJsonAsync<JsonElement>($"/api/v1/conversations/{conversationId}");
        Assert.Equal((2L, 1L, 1L), (mine.GetProperty("lastSequence").GetInt64(), mine.GetProperty("lastReadSequence").GetInt64(), mine.GetProperty("unread").GetInt64()));
        var theirs = await pair.Author.Client.GetFromJsonAsync<JsonElement>($"/api/v1/conversations/{conversationId}");
        Assert.Equal((2L, 0L), (theirs.GetProperty("lastReadSequence").GetInt64(), theirs.GetProperty("unread").GetInt64()));
    }

    [Theory]
    [InlineData("", "message.body_invalid")]
    [InlineData("   ", "message.body_invalid")]
    [InlineData("bell\u0007", "message.body_invalid")]
    public async Task Invalid_messages_are_refused_without_storing_anything(string body, string code)
    {
        var pair = await PairAsync();
        var conversationId = await OpenAsync(pair);

        var refused = await pair.Requester.PostAsync($"/api/v1/conversations/{conversationId}/messages", new { clientMessageId = Guid.NewGuid(), body });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Equal(code, await CodeAsync(refused));

        var tooLong = await pair.Requester.PostAsync($"/api/v1/conversations/{conversationId}/messages", new { clientMessageId = Guid.NewGuid(), body = new string('a', 2001) });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooLong.StatusCode);

        var noDeliveryId = await pair.Requester.PostAsync($"/api/v1/conversations/{conversationId}/messages", new { clientMessageId = Guid.Empty, body = "Hi" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, noDeliveryId.StatusCode);
        Assert.Equal("message.delivery_id_required", await CodeAsync(noDeliveryId));

        var conversation = await pair.Requester.Client.GetFromJsonAsync<JsonElement>($"/api/v1/conversations/{conversationId}");
        Assert.Equal(0, conversation.GetProperty("lastSequence").GetInt64());
        Assert.Empty(factory.Notifier.For(conversationId));
    }

    [Fact]
    public async Task Outsiders_cannot_write_and_cancelled_or_blocked_conversations_stop_taking_messages()
    {
        var pair = await PairAsync();
        var conversationId = await OpenAsync(pair);
        var (outsider, _) = await MemberAsync("outsider");

        var stranger = await outsider.PostAsync($"/api/v1/conversations/{conversationId}/messages", new { clientMessageId = Guid.NewGuid(), body = "Hello?" });
        Assert.Equal(HttpStatusCode.NotFound, stranger.StatusCode);
        Assert.Equal("conversation.not_found", await CodeAsync(stranger));

        // A block (either way) stops new messages; the blocked member is not told why.
        Assert.Equal(HttpStatusCode.NoContent, (await pair.Author.PutAsync($"/api/v1/members/me/blocks/{pair.RequesterId}")).StatusCode);
        foreach (var member in new[] { pair.Requester, pair.Author })
        {
            var blocked = await member.PostAsync($"/api/v1/conversations/{conversationId}/messages", new { clientMessageId = Guid.NewGuid(), body = "Still there?" });
            Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
            Assert.Equal("conversation.unavailable", await CodeAsync(blocked));
        }

        Assert.Equal(HttpStatusCode.NoContent, (await pair.Author.DeleteAsync($"/api/v1/members/me/blocks/{pair.RequesterId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await pair.Requester.PostAsync($"/api/v1/conversations/{conversationId}/messages", new { clientMessageId = Guid.NewGuid(), body = "Back again" })).StatusCode);

        // Cancelling the exchange leaves the conversation readable but closed.
        Assert.Equal(HttpStatusCode.OK, (await pair.Requester.PostAsync($"/api/v1/exchanges/{pair.ExchangeId}/cancel", new { version = 2 })).StatusCode);
        var closed = await pair.Author.PostAsync($"/api/v1/conversations/{conversationId}/messages", new { clientMessageId = Guid.NewGuid(), body = "Why?" });
        Assert.Equal(HttpStatusCode.Conflict, closed.StatusCode);
        Assert.Equal("conversation.closed", await CodeAsync(closed));

        var view = await pair.Author.Client.GetFromJsonAsync<JsonElement>($"/api/v1/conversations/{conversationId}");
        Assert.False(view.GetProperty("acceptsMessages").GetBoolean());
        Assert.Equal("cancelled", view.GetProperty("exchangeStatus").GetString());
        Assert.Equal(1, view.GetProperty("lastSequence").GetInt64());
    }

    [Fact]
    public async Task A_failed_notice_never_loses_the_stored_message()
    {
        var pair = await PairAsync();
        var conversationId = await OpenAsync(pair);

        factory.Notifier.Fail = true;
        try
        {
            var sent = await pair.Requester.PostAsync($"/api/v1/conversations/{conversationId}/messages", new { clientMessageId = Guid.NewGuid(), body = "Transport is down" });
            Assert.Equal(HttpStatusCode.Created, sent.StatusCode);
        }
        finally
        {
            factory.Notifier.Fail = false;
        }

        var view = await pair.Author.Client.GetFromJsonAsync<JsonElement>($"/api/v1/conversations/{conversationId}");
        Assert.Equal(1, view.GetProperty("lastSequence").GetInt64());
        Assert.True(Assert.Single(factory.Notifier.For(conversationId)).AlreadyStored);
    }

    [Fact]
    public async Task Concurrent_senders_get_distinct_consecutive_sequence_numbers()
    {
        var pair = await PairAsync();
        var conversationId = await OpenAsync(pair);

        var sends = Enumerable.Range(0, 12).Select(index => (index % 2 == 0 ? pair.Requester : pair.Author)
            .PostAsync($"/api/v1/conversations/{conversationId}/messages", new { clientMessageId = Guid.NewGuid(), body = $"Message {index}" }));
        var responses = await Task.WhenAll(sends);

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
        var sequences = new List<long>();
        foreach (var response in responses)
        {
            sequences.Add((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetProperty("sequence").GetInt64());
        }

        Assert.Equal(Enumerable.Range(1, 12).Select(value => (long)value), sequences.Order());
    }

    [Fact]
    public async Task The_hub_needs_a_session_and_only_lets_members_join()
    {
        await using var anonymous = factory.NewHubConnection(new CookieContainer());
        var refused = await Assert.ThrowsAnyAsync<HttpRequestException>(() => anonymous.StartAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);

        var pair = await PairAsync();
        var conversationId = await OpenAsync(pair);
        var (_, outsiderJar, _) = await JarMemberAsync("outsider");

        await using var outsider = factory.NewHubConnection(outsiderJar);
        await outsider.StartAsync();
        var join = await Assert.ThrowsAsync<HubException>(() => outsider.InvokeAsync<JsonElement>("JoinConversation", conversationId));
        Assert.Contains("conversation.not_found", join.Message);
        var send = await Assert.ThrowsAsync<HubException>(() => outsider.InvokeAsync<JsonElement>("SendMessage", conversationId, Guid.NewGuid(), "Let me in"));
        Assert.Contains("conversation.not_found", send.Message);

        var unknown = await Assert.ThrowsAsync<HubException>(() => outsider.InvokeAsync<JsonElement>("JoinConversation", Guid.NewGuid()));
        Assert.Contains("conversation.not_found", unknown.Message);
    }

    [Fact]
    public async Task Joined_members_receive_stored_messages_and_every_member_gets_activity()
    {
        var pair = await PairAsync();
        var conversationId = await OpenAsync(pair);

        await using var authorHub = factory.NewHubConnection(pair.AuthorJar);
        var received = Channel.CreateUnbounded<JsonElement>();
        var authorActivity = Channel.CreateUnbounded<JsonElement>();
        authorHub.On<JsonElement>("MessageCreated", message => received.Writer.TryWrite(message));
        authorHub.On<JsonElement>("ConversationUpdated", notice => authorActivity.Writer.TryWrite(notice));
        await authorHub.StartAsync();
        var joined = await authorHub.InvokeAsync<JsonElement>("JoinConversation", conversationId);
        Assert.Equal(0, joined.GetProperty("lastSequence").GetInt64());

        // The requester's connection never joins, but still hears about activity.
        await using var requesterHub = factory.NewHubConnection(pair.RequesterJar);
        var activity = Channel.CreateUnbounded<JsonElement>();
        requesterHub.On<JsonElement>("ConversationUpdated", notice => activity.Writer.TryWrite(notice));
        await requesterHub.StartAsync();

        var deliveryId = Guid.NewGuid();
        var sent = await requesterHub.InvokeAsync<JsonElement>("SendMessage", conversationId, deliveryId, "Sent over the hub");
        Assert.False(sent.GetProperty("replayed").GetBoolean());
        Assert.Equal(1, sent.GetProperty("message").GetProperty("sequence").GetInt64());

        var pushed = await ReadAsync(received);
        Assert.Equal("Sent over the hub", pushed.GetProperty("body").GetString());
        Assert.Equal(deliveryId, pushed.GetProperty("clientMessageId").GetGuid());
        var notice = await ReadAsync(activity);
        Assert.Equal((conversationId, 1L), (notice.GetProperty("conversationId").GetGuid(), notice.GetProperty("lastSequence").GetInt64()));

        // A hub retry with the same delivery id is a replay, announced again (clients dedupe by id).
        var retried = await requesterHub.InvokeAsync<JsonElement>("SendMessage", conversationId, deliveryId, "Sent over the hub");
        Assert.True(retried.GetProperty("replayed").GetBoolean());
        Assert.Equal(pushed.GetProperty("id").GetGuid(), (await ReadAsync(received)).GetProperty("id").GetGuid());

        // Refusals carry the error code.
        var reused = await Assert.ThrowsAsync<HubException>(() => requesterHub.InvokeAsync<JsonElement>("SendMessage", conversationId, deliveryId, "Different text"));
        Assert.Contains("message.delivery_id_reused: ", reused.Message);

        // After leaving, the conversation's messages stop arriving on that connection;
        // its activity notice (sent after the group message) still does.
        await authorHub.InvokeAsync("LeaveConversation", conversationId);
        await requesterHub.InvokeAsync<JsonElement>("SendMessage", conversationId, Guid.NewGuid(), "Anyone?");
        while ((await ReadAsync(authorActivity)).GetProperty("lastSequence").GetInt64() < 2)
        {
        }

        Assert.False(received.Reader.TryRead(out _));
    }

    private static async Task<JsonElement> ReadAsync(Channel<JsonElement> channel)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        return await channel.Reader.ReadAsync(timeout.Token);
    }

    private sealed record Pair(
        ApiSession Requester,
        CookieContainer RequesterJar,
        Guid RequesterId,
        ApiSession Author,
        CookieContainer AuthorJar,
        Guid AuthorId,
        Guid ExchangeId);

    private async Task<Pair> PairAsync(bool accept = true)
    {
        await factory.WithServiceAsync<SeedResult, DemoDataSeeder>(seeder => seeder.SeedAsync(includeDemoMembers: false));
        var (author, authorJar, authorId) = await JarMemberAsync("author", "Laura Author");
        var (requester, requesterJar, requesterId) = await JarMemberAsync("requester", "Tomás Requester");

        var post = await author.PostAsync("/api/v1/posts", new
        {
            kind = "offer",
            skill = "gardening",
            title = $"Balcony gardening {Guid.NewGuid():N}"[..40],
            body = "Pots, soil and watering.",
            sessionMinutes = 60,
            publish = true,
        });
        Assert.Equal(HttpStatusCode.Created, post.StatusCode);
        var postId = (await post.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var invited = await requester.PostAsync("/api/v1/exchanges", new { postId });
        Assert.Equal(HttpStatusCode.Created, invited.StatusCode);
        var exchangeId = (await invited.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var pair = new Pair(requester, requesterJar, requesterId, author, authorJar, authorId, exchangeId);
        if (accept)
        {
            await AcceptAsync(pair);
        }

        return pair;
    }

    private static async Task AcceptAsync(Pair pair) =>
        Assert.Equal(HttpStatusCode.OK, (await pair.Author.PostAsync($"/api/v1/exchanges/{pair.ExchangeId}/accept", new { version = 1 })).StatusCode);

    private static async Task<Guid> OpenAsync(Pair pair)
    {
        var response = await pair.Requester.PostAsync("/api/v1/conversations", new { exchangeId = pair.ExchangeId });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task<(ApiSession Session, Guid Id)> MemberAsync(string prefix)
    {
        var (session, _, id) = await JarMemberAsync(prefix);
        return (session, id);
    }

    private async Task<(ApiSession Session, CookieContainer Jar, Guid Id)> JarMemberAsync(string prefix, string displayName = "Messaging Member")
    {
        var (session, jar) = factory.NewJarSession();
        var id = await session.RegisterAsync($"{prefix}-{Guid.NewGuid():N}@example.org", displayName);
        await session.SetProfileAsync(displayName, "members");
        return (session, jar, id);
    }

    private static async Task<List<Guid>> ListIdsAsync(ApiSession session)
    {
        var page = await session.Client.GetFromJsonAsync<JsonElement>("/api/v1/conversations");
        return [.. page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid())];
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();
}
