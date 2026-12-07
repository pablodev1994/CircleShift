using CircleShift.Domain.Exchanges;
using CircleShift.Domain.Members;
using CircleShift.Domain.Posts;
using CircleShift.Domain.Sessions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CircleShift.Infrastructure.Persistence.Configurations;

internal sealed class ExchangeSessionConfiguration : IEntityTypeConfiguration<ExchangeSession>
{
    public void Configure(EntityTypeBuilder<ExchangeSession> builder)
    {
        builder.ToTable("exchange_sessions", table =>
        {
            table.HasCheckConstraint("ck_exchange_sessions_status", "status IN ('scheduled', 'completed', 'cancelled')");
            table.HasCheckConstraint("ck_exchange_sessions_not_self", "provider_id <> learner_id");
            table.HasCheckConstraint(
                "ck_exchange_sessions_scheduled_by",
                "scheduled_by_id = provider_id OR scheduled_by_id = learner_id");
            table.HasCheckConstraint(
                "ck_exchange_sessions_minutes",
                $"minutes BETWEEN {Post.SessionMinutesMin} AND {Post.SessionMinutesMax}");
            // The end is the start plus the settled minutes, so the booked time and the credits always agree.
            table.HasCheckConstraint("ck_exchange_sessions_length", "end_at = start_at + make_interval(mins => minutes)");
            table.HasCheckConstraint("ck_exchange_sessions_revision", "revision >= 1");
            table.HasCheckConstraint(
                "ck_exchange_sessions_completed_at",
                "(status = 'completed') = (completed_at IS NOT NULL)");
            table.HasCheckConstraint(
                "ck_exchange_sessions_cancelled_at",
                "(status = 'cancelled') = (cancelled_at IS NOT NULL)");
        });
        builder.HasKey(session => session.Id).HasName("pk_exchange_sessions");

        builder.HasOne<Exchange>()
            .WithMany()
            .HasForeignKey(session => session.ExchangeId)
            .HasConstraintName("fk_exchange_sessions_exchange")
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Member>()
            .WithMany()
            .HasForeignKey(session => session.ProviderId)
            .HasConstraintName("fk_exchange_sessions_provider")
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Member>()
            .WithMany()
            .HasForeignKey(session => session.LearnerId)
            .HasConstraintName("fk_exchange_sessions_learner")
            .OnDelete(DeleteBehavior.Restrict);

        // One live session per exchange; a cancelled one does not count.
        builder.HasIndex(session => session.ExchangeId)
            .IsUnique()
            .HasFilter("status <> 'cancelled'")
            .HasDatabaseName("ux_exchange_sessions_live_per_exchange");
        builder.HasIndex(session => new { session.ProviderId, session.StartAt }).HasDatabaseName("ix_exchange_sessions_provider_start");
        builder.HasIndex(session => new { session.LearnerId, session.StartAt }).HasDatabaseName("ix_exchange_sessions_learner_start");

        builder.HasMany(session => session.Bookings)
            .WithOne()
            .HasForeignKey(booking => booking.SessionId)
            .HasConstraintName("fk_session_bookings_session")
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(session => session.Bookings).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasMany(session => session.Confirmations)
            .WithOne()
            .HasForeignKey(confirmation => confirmation.SessionId)
            .HasConstraintName("fk_completion_confirmations_session")
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(session => session.Confirmations).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Property(session => session.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(session => session.ExchangeId).HasColumnName("exchange_id");
        builder.Property(session => session.ProviderId).HasColumnName("provider_id");
        builder.Property(session => session.LearnerId).HasColumnName("learner_id");
        builder.Property(session => session.StartAt).HasColumnName("start_at");
        builder.Property(session => session.EndAt).HasColumnName("end_at");
        builder.Property(session => session.Minutes).HasColumnName("minutes");
        builder.Property(session => session.Status)
            .HasColumnName("status")
            .HasConversion(status => status.ToName(), name => ParseStatus(name))
            .HasMaxLength(16)
            .IsRequired();

        // Optimistic concurrency: confirmations and cancellations only land on the revision that was read.
        builder.Property(session => session.Revision).HasColumnName("revision").IsConcurrencyToken();
        builder.Property(session => session.ScheduledById).HasColumnName("scheduled_by_id");
        builder.Property(session => session.CreatedAt).HasColumnName("created_at");
        builder.Property(session => session.UpdatedAt).HasColumnName("updated_at");
        builder.Property(session => session.CompletedAt).HasColumnName("completed_at");
        builder.Property(session => session.CancelledAt).HasColumnName("cancelled_at");
    }

    internal static SessionStatus ParseStatus(string name) =>
        SessionStatuses.TryParse(name, out var status)
            ? status
            : throw new InvalidOperationException($"Unknown session status '{name}' in the database.");
}

internal sealed class SessionBookingConfiguration : IEntityTypeConfiguration<SessionBooking>
{
    public void Configure(EntityTypeBuilder<SessionBooking> builder)
    {
        // The exclusion constraint ex_session_bookings_no_overlap (btree_gist) is added in the migration:
        // a member's unreleased bookings never overlap.
        // The trigger trg_session_bookings_match_session checks that the member takes part in the session and the times match it.
        builder.ToTable("session_bookings", table => table.HasCheckConstraint("ck_session_bookings_period", "end_at > start_at"));
        builder.HasKey(booking => new { booking.SessionId, booking.MemberId }).HasName("pk_session_bookings");

        builder.HasOne<Member>()
            .WithMany()
            .HasForeignKey(booking => booking.MemberId)
            .HasConstraintName("fk_session_bookings_member")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(booking => new { booking.MemberId, booking.StartAt })
            .HasFilter("released_at IS NULL")
            .HasDatabaseName("ix_session_bookings_active_member_start");

        builder.Property(booking => booking.SessionId).HasColumnName("session_id");
        builder.Property(booking => booking.MemberId).HasColumnName("member_id");
        builder.Property(booking => booking.StartAt).HasColumnName("start_at");
        builder.Property(booking => booking.EndAt).HasColumnName("end_at");
        builder.Property(booking => booking.ReleasedAt).HasColumnName("released_at");
        builder.Ignore(booking => booking.IsActive);
    }
}

internal sealed class CompletionConfirmationConfiguration : IEntityTypeConfiguration<CompletionConfirmation>
{
    public void Configure(EntityTypeBuilder<CompletionConfirmation> builder)
    {
        // The trigger trg_completion_confirmations_participant only lets the session's two participants confirm; rows are never changed.
        builder.ToTable("completion_confirmations");
        builder.HasKey(confirmation => confirmation.Id).HasName("pk_completion_confirmations");

        builder.HasOne<Member>()
            .WithMany()
            .HasForeignKey(confirmation => confirmation.MemberId)
            .HasConstraintName("fk_completion_confirmations_member")
            .OnDelete(DeleteBehavior.Restrict);

        // A participant confirms a session once; a retried confirmation cannot add a second row.
        builder.HasIndex(confirmation => new { confirmation.SessionId, confirmation.MemberId })
            .IsUnique()
            .HasDatabaseName("ux_completion_confirmations_session_member");

        builder.Property(confirmation => confirmation.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(confirmation => confirmation.SessionId).HasColumnName("session_id");
        builder.Property(confirmation => confirmation.MemberId).HasColumnName("member_id");
        builder.Property(confirmation => confirmation.ConfirmedAt).HasColumnName("confirmed_at");
    }
}
