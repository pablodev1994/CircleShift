using CircleShift.Domain.Exchanges;
using CircleShift.Domain.Members;
using CircleShift.Domain.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CircleShift.Infrastructure.Persistence.Configurations;

internal sealed class ConversationConfiguration : IEntityTypeConfiguration<Conversation>
{
    public void Configure(EntityTypeBuilder<Conversation> builder)
    {
        builder.ToTable("conversations", table =>
        {
            table.HasCheckConstraint("ck_conversations_last_sequence", "last_sequence >= 0");
            table.HasCheckConstraint(
                "ck_conversations_last_message_at",
                "(last_sequence = 0) = (last_message_at IS NULL)");
        });
        builder.HasKey(conversation => conversation.Id).HasName("pk_conversations");

        // One conversation per exchange; a parallel open loses on this index and reloads the winner.
        builder.HasIndex(conversation => conversation.ExchangeId).IsUnique().HasDatabaseName("ux_conversations_exchange_id");
        builder.HasOne<Exchange>()
            .WithMany()
            .HasForeignKey(conversation => conversation.ExchangeId)
            .HasConstraintName("fk_conversations_exchange")
            .OnDelete(DeleteBehavior.Cascade);

        builder.Property(conversation => conversation.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(conversation => conversation.ExchangeId).HasColumnName("exchange_id");

        // Sequence allocation also checks the value read, so a lost race fails instead of reusing a number.
        builder.Property(conversation => conversation.LastSequence).HasColumnName("last_sequence").IsConcurrencyToken();
        builder.Property(conversation => conversation.CreatedAt).HasColumnName("created_at");
        builder.Property(conversation => conversation.LastMessageAt).HasColumnName("last_message_at");
    }
}

internal sealed class ConversationMemberConfiguration : IEntityTypeConfiguration<ConversationMember>
{
    public void Configure(EntityTypeBuilder<ConversationMember> builder)
    {
        builder.ToTable("conversation_members", table =>
            table.HasCheckConstraint("ck_conversation_members_last_read", "last_read_sequence >= 0"));
        builder.HasKey(member => new { member.ConversationId, member.MemberId }).HasName("pk_conversation_members");

        // "My conversations" starts from the member.
        builder.HasIndex(member => member.MemberId).HasDatabaseName("ix_conversation_members_member_id");

        builder.HasOne<Conversation>()
            .WithMany()
            .HasForeignKey(member => member.ConversationId)
            .HasConstraintName("fk_conversation_members_conversation")
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Member>()
            .WithMany()
            .HasForeignKey(member => member.MemberId)
            .HasConstraintName("fk_conversation_members_member")
            .OnDelete(DeleteBehavior.Cascade);

        builder.Property(member => member.ConversationId).HasColumnName("conversation_id");
        builder.Property(member => member.MemberId).HasColumnName("member_id");
        builder.Property(member => member.JoinedAt).HasColumnName("joined_at");
        builder.Property(member => member.LastReadSequence).HasColumnName("last_read_sequence");
    }
}

internal sealed class MessageConfiguration : IEntityTypeConfiguration<Message>
{
    public void Configure(EntityTypeBuilder<Message> builder)
    {
        builder.ToTable("messages", table =>
        {
            table.HasCheckConstraint("ck_messages_sequence", "sequence >= 1");
            table.HasCheckConstraint(
                "ck_messages_body_length",
                $"char_length(body) BETWEEN 1 AND {Message.BodyMaxLength}");
        });
        builder.HasKey(message => message.Id).HasName("pk_messages");

        // Gap-free order per conversation; also the history and catch-up index.
        builder.HasIndex(message => new { message.ConversationId, message.Sequence })
            .IsUnique()
            .HasDatabaseName("ux_messages_conversation_sequence");

        // A delivery id is used once per sender and conversation: retries find the stored message.
        builder.HasIndex(message => new { message.ConversationId, message.SenderId, message.ClientMessageId })
            .IsUnique()
            .HasDatabaseName("ux_messages_delivery_id");

        // Only members write: the sender must hold a seat in the conversation.
        builder.HasOne<ConversationMember>()
            .WithMany()
            .HasForeignKey(message => new { message.ConversationId, message.SenderId })
            .HasConstraintName("fk_messages_sender_membership")
            .OnDelete(DeleteBehavior.Cascade);

        builder.Property(message => message.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(message => message.ConversationId).HasColumnName("conversation_id");
        builder.Property(message => message.Sequence).HasColumnName("sequence");
        builder.Property(message => message.SenderId).HasColumnName("sender_id");
        builder.Property(message => message.ClientMessageId).HasColumnName("client_message_id");
        builder.Property(message => message.Body).HasColumnName("body").HasMaxLength(Message.BodyMaxLength).IsRequired();
        builder.Property(message => message.CreatedAt).HasColumnName("created_at");
    }
}

internal sealed class MessageOutboxEntryConfiguration : IEntityTypeConfiguration<MessageOutboxEntry>
{
    public void Configure(EntityTypeBuilder<MessageOutboxEntry> builder)
    {
        builder.ToTable("message_outbox", table =>
        {
            table.HasCheckConstraint("ck_message_outbox_status", "status IN ('pending', 'delivered', 'abandoned')");
            table.HasCheckConstraint("ck_message_outbox_delivered_at", "(status = 'delivered') = (delivered_at IS NOT NULL)");
            table.HasCheckConstraint("ck_message_outbox_attempts", "attempts >= 0");
            table.HasCheckConstraint("ck_message_outbox_abandoned_error", "status <> 'abandoned' OR last_error IS NOT NULL");
        });

        // One notice per message, written in the message's transaction.
        builder.HasKey(entry => entry.MessageId).HasName("pk_message_outbox");
        builder.HasOne<Message>()
            .WithOne()
            .HasForeignKey<MessageOutboxEntry>(entry => entry.MessageId)
            .HasConstraintName("fk_message_outbox_message")
            .OnDelete(DeleteBehavior.Cascade);

        // The relay's claim query: due pending notices, oldest first.
        builder.HasIndex(entry => new { entry.NextAttemptAt, entry.MessageId })
            .HasFilter("status = 'pending'")
            .HasDatabaseName("ix_message_outbox_pending_due");

        builder.Property(entry => entry.MessageId).HasColumnName("message_id").ValueGeneratedNever();
        builder.Property(entry => entry.ConversationId).HasColumnName("conversation_id");

        // The request and a relay may both finish the same notice; the first write wins, the other is dropped.
        builder.Property(entry => entry.Status)
            .HasColumnName("status")
            .HasConversion(status => status.ToName(), name => MessageOutboxStatusNames.Parse(name))
            .HasMaxLength(16)
            .IsRequired()
            .IsConcurrencyToken();
        builder.Property(entry => entry.Attempts).HasColumnName("attempts");
        builder.Property(entry => entry.CreatedAt).HasColumnName("created_at");
        builder.Property(entry => entry.NextAttemptAt).HasColumnName("next_attempt_at");
        builder.Property(entry => entry.DeliveredAt).HasColumnName("delivered_at");
        builder.Property(entry => entry.LastError).HasColumnName("last_error").HasMaxLength(MessageOutboxEntry.ErrorCodeMaxLength);
    }
}
