using CircleShift.Domain.Exchanges;
using CircleShift.Domain.Members;
using CircleShift.Domain.Posts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CircleShift.Infrastructure.Persistence.Configurations;

internal sealed class ExchangeConfiguration : IEntityTypeConfiguration<Exchange>
{
    private const string StatusNames = "'proposed', 'accepted', 'declined', 'expired', 'cancelled', 'scheduled', 'completed'";

    public void Configure(EntityTypeBuilder<Exchange> builder)
    {
        builder.ToTable("exchanges", table =>
        {
            table.HasCheckConstraint("ck_exchanges_status", $"status IN ({StatusNames})");
            table.HasCheckConstraint("ck_exchanges_not_self", "requester_id <> recipient_id");
            table.HasCheckConstraint("ck_exchanges_provider", "provider_id = requester_id OR provider_id = recipient_id");
            table.HasCheckConstraint(
                "ck_exchanges_session_minutes",
                $"session_minutes BETWEEN {Post.SessionMinutesMin} AND {Post.SessionMinutesMax}");
            table.HasCheckConstraint("ck_exchanges_message_length", $"char_length(message) <= {Exchange.MessageMaxLength}");
            table.HasCheckConstraint("ck_exchanges_version", "version >= 1");
            table.HasCheckConstraint("ck_exchanges_expires_after_created", "expires_at > created_at");
            // Accepted and declined invitations record when they were answered.
            table.HasCheckConstraint(
                "ck_exchanges_responded_at",
                "status NOT IN ('accepted', 'declined') OR responded_at IS NOT NULL");
        });
        builder.HasKey(exchange => exchange.Id).HasName("pk_exchanges");

        builder.HasOne<Post>()
            .WithMany()
            .HasForeignKey(exchange => exchange.PostId)
            .HasConstraintName("fk_exchanges_post")
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Member>()
            .WithMany()
            .HasForeignKey(exchange => exchange.RequesterId)
            .HasConstraintName("fk_exchanges_requester")
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Member>()
            .WithMany()
            .HasForeignKey(exchange => exchange.RecipientId)
            .HasConstraintName("fk_exchanges_recipient")
            .OnDelete(DeleteBehavior.Cascade);

        // One open invitation per member and post; a new one is possible once it is closed.
        builder.HasIndex(exchange => new { exchange.PostId, exchange.RequesterId })
            .IsUnique()
            .HasFilter("status IN ('proposed', 'accepted', 'scheduled')")
            .HasDatabaseName("ux_exchanges_open_per_post_requester");

        // "Sent" and "received" lists, most recently changed first.
        builder.HasIndex(exchange => new { exchange.RequesterId, exchange.UpdatedAt }).HasDatabaseName("ix_exchanges_requester_updated");
        builder.HasIndex(exchange => new { exchange.RecipientId, exchange.UpdatedAt }).HasDatabaseName("ix_exchanges_recipient_updated");

        // Expiry sweeps only look at unanswered invitations.
        builder.HasIndex(exchange => exchange.ExpiresAt)
            .HasFilter("status = 'proposed'")
            .HasDatabaseName("ix_exchanges_proposed_expires_at");

        builder.Property(exchange => exchange.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(exchange => exchange.PostId).HasColumnName("post_id");
        builder.Property(exchange => exchange.RequesterId).HasColumnName("requester_id");
        builder.Property(exchange => exchange.RecipientId).HasColumnName("recipient_id");
        builder.Property(exchange => exchange.ProviderId).HasColumnName("provider_id");
        builder.Property(exchange => exchange.SessionMinutes).HasColumnName("session_minutes");
        builder.Property(exchange => exchange.Message).HasColumnName("message").HasMaxLength(Exchange.MessageMaxLength).IsRequired();
        builder.Property(exchange => exchange.Status)
            .HasColumnName("status")
            .HasConversion(status => status.ToName(), name => ParseStatus(name))
            .HasMaxLength(16)
            .IsRequired();

        // Optimistic concurrency: an UPDATE only lands if the row still has the version that was read.
        builder.Property(exchange => exchange.Version).HasColumnName("version").IsConcurrencyToken();
        builder.Property(exchange => exchange.CreatedAt).HasColumnName("created_at");
        builder.Property(exchange => exchange.UpdatedAt).HasColumnName("updated_at");
        builder.Property(exchange => exchange.ExpiresAt).HasColumnName("expires_at");
        builder.Property(exchange => exchange.RespondedAt).HasColumnName("responded_at");
    }

    internal static ExchangeStatus ParseStatus(string name) =>
        ExchangeStatuses.TryParse(name, out var status)
            ? status
            : throw new InvalidOperationException($"Unknown exchange status '{name}' in the database.");
}

internal sealed class ExchangeEventConfiguration : IEntityTypeConfiguration<ExchangeEvent>
{
    private const string StatusNames = "'proposed', 'accepted', 'declined', 'expired', 'cancelled', 'scheduled', 'completed'";

    public void Configure(EntityTypeBuilder<ExchangeEvent> builder)
    {
        builder.ToTable("exchange_events", table =>
        {
            table.HasCheckConstraint("ck_exchange_events_to_status", $"to_status IN ({StatusNames})");
            table.HasCheckConstraint("ck_exchange_events_from_status", $"from_status IS NULL OR from_status IN ({StatusNames})");
            // The invitation is version 1 and the only event without a previous status.
            table.HasCheckConstraint("ck_exchange_events_first", "(version = 1) = (from_status IS NULL)");
            table.HasCheckConstraint("ck_exchange_events_reason_length", $"char_length(reason) <= {Exchange.ReasonMaxLength}");
        });
        builder.HasKey(item => item.Id).HasName("pk_exchange_events");

        builder.HasOne<Exchange>()
            .WithMany()
            .HasForeignKey(item => item.ExchangeId)
            .HasConstraintName("fk_exchange_events_exchange")
            .OnDelete(DeleteBehavior.Cascade);

        // Each version is recorded once, which also rejects a second writer that slipped past the version check.
        builder.HasIndex(item => new { item.ExchangeId, item.Version })
            .IsUnique()
            .HasDatabaseName("ux_exchange_events_exchange_version");

        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.ExchangeId).HasColumnName("exchange_id");
        builder.Property(item => item.Version).HasColumnName("version");
        builder.Property(item => item.ActorId).HasColumnName("actor_id");
        builder.Property(item => item.FromStatus)
            .HasColumnName("from_status")
            .HasConversion(
                status => status.HasValue ? status.Value.ToName() : null,
                name => name == null ? null : (ExchangeStatus?)ExchangeConfiguration.ParseStatus(name))
            .HasMaxLength(16);
        builder.Property(item => item.ToStatus)
            .HasColumnName("to_status")
            .HasConversion(status => status.ToName(), name => ExchangeConfiguration.ParseStatus(name))
            .HasMaxLength(16)
            .IsRequired();
        builder.Property(item => item.Reason).HasColumnName("reason").HasMaxLength(Exchange.ReasonMaxLength);
        builder.Property(item => item.OccurredAt).HasColumnName("occurred_at");
    }
}
