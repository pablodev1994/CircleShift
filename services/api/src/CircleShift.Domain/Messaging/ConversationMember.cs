namespace CircleShift.Domain.Messaging;

/// <summary>
/// A member's seat in a conversation: the only thing that grants access to
/// its messages, its hub group and its notifications.
/// </summary>
public sealed class ConversationMember
{
    private ConversationMember()
    {
    }

    public Guid ConversationId { get; private set; }

    public Guid MemberId { get; private set; }

    public DateTimeOffset JoinedAt { get; private set; }

    /// <summary>Sequence of the newest message this member has read; 0 before reading any.</summary>
    public long LastReadSequence { get; private set; }

    public static ConversationMember Join(Guid conversationId, Guid memberId, DateTimeOffset now)
    {
        if (conversationId == Guid.Empty || memberId == Guid.Empty)
        {
            throw new DomainException("conversation.member_required", "A conversation member needs a conversation and a member.");
        }

        return new ConversationMember { ConversationId = conversationId, MemberId = memberId, JoinedAt = now.ToUniversalTime() };
    }

    /// <summary>Your own message counts as read.</summary>
    public void MarkRead(long sequence)
    {
        if (sequence > LastReadSequence)
        {
            LastReadSequence = sequence;
        }
    }
}
