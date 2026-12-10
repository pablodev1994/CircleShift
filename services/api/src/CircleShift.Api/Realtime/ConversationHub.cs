using CircleShift.Api.Authorization;
using CircleShift.Api.Controllers;
using CircleShift.Domain;
using CircleShift.Infrastructure.Messaging;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace CircleShift.Api.Realtime;

/// <summary>
/// Real-time messaging at <c>/hubs/conversations</c>. Connecting needs the
/// same signed-in adult session cookie as the REST API. Every call checks
/// conversation membership in the database again, so a connection cannot
/// outlive a lost seat; refusals are <see cref="HubException"/>s whose message
/// starts with the error code (<c>conversation.not_found: …</c>).
/// </summary>
[Authorize]
public sealed class ConversationHub(ConversationService conversations, ILogger<ConversationHub> logger) : Hub<IConversationClient>
{
    public const string Path = "/hubs/conversations";

    public static string GroupOf(Guid conversationId) => $"conversation:{conversationId:N}";

    /// <summary>
    /// Subscribes this connection to a conversation's messages. Returns the
    /// conversation, whose <c>lastSequence</c> tells the client whether it
    /// missed messages while away.
    /// </summary>
    public async Task<ConversationResponse> JoinConversation(Guid conversationId)
    {
        var memberId = Context.User!.RequireMemberId();
        var conversation = await conversations.FindAsync(memberId, conversationId, Context.ConnectionAborted);
        if (conversation is null)
        {
            logger.LogInformation("Member {MemberId} was refused conversation {ConversationId}", memberId, conversationId);
            throw Refused("conversation.not_found", "No conversation with this id.");
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, GroupOf(conversationId), Context.ConnectionAborted);
        return ConversationResponse.From(conversation);
    }

    public Task LeaveConversation(Guid conversationId) =>
        Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupOf(conversationId), Context.ConnectionAborted);

    /// <summary>
    /// Stores a message, then announces it to the conversation. Pick a new
    /// <paramref name="clientMessageId"/> per message and reuse it on retries.
    /// </summary>
    public async Task<SentMessageResponse> SendMessage(Guid conversationId, Guid clientMessageId, string body)
    {
        try
        {
            var result = await conversations.SendAsync(
                Context.User!.RequireMemberId(), conversationId, clientMessageId, body, Context.ConnectionAborted);
            return SentMessageResponse.From(result);
        }
        catch (DomainException error)
        {
            throw Refused(error.Code, error.Message);
        }
    }

    private static HubException Refused(string code, string message) => new($"{code}: {message}");
}

/// <summary>What the server pushes to connected clients.</summary>
public interface IConversationClient
{
    /// <summary>A stored message, sent to connections that joined its conversation. May repeat; dedupe by id.</summary>
    Task MessageCreated(MessageResponse message);

    /// <summary>A small notice to every member's connections (inbox badges), joined or not.</summary>
    Task ConversationUpdated(ConversationActivity activity);
}

public sealed record ConversationActivity(Guid ConversationId, long LastSequence, Guid SenderId, DateTimeOffset At);
