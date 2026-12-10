using CircleShift.Api.Controllers;
using CircleShift.Application.Abstractions;
using Microsoft.AspNetCore.SignalR;

namespace CircleShift.Api.Realtime;

/// <summary>
/// Announces stored messages over SignalR: the full message to connections
/// that joined the conversation, and an activity notice to each member's own
/// connections (user id = member id from the session).
/// </summary>
public sealed class SignalRMessageNotifier(IHubContext<ConversationHub, IConversationClient> hub) : IMessageNotifier
{
    public async Task MessageStoredAsync(StoredMessageNotice notice, CancellationToken cancellationToken = default)
    {
        var message = new MessageResponse(
            notice.MessageId,
            notice.ConversationId,
            notice.Sequence,
            notice.SenderId,
            notice.ClientMessageId,
            notice.Body,
            notice.CreatedAt);
        await hub.Clients.Group(ConversationHub.GroupOf(notice.ConversationId)).MessageCreated(message);
        await hub.Clients
            .Users([.. notice.MemberIds.Select(id => id.ToString())])
            .ConversationUpdated(new ConversationActivity(notice.ConversationId, notice.Sequence, notice.SenderId, notice.CreatedAt));
    }
}
