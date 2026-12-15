using CircleShift.Domain.Circles;
using CircleShift.Domain.Members;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CircleShift.Infrastructure.Persistence.Configurations;

internal sealed class CircleConfiguration : IEntityTypeConfiguration<Circle>
{
    public void Configure(EntityTypeBuilder<Circle> builder)
    {
        builder.ToTable("circles", table =>
        {
            table.HasCheckConstraint(
                "ck_circles_name",
                $"char_length(name) BETWEEN {Circle.NameMinLength} AND {Circle.NameMaxLength} AND name = btrim(name)");
            table.HasCheckConstraint("ck_circles_name_key", "name_key = lower(name)");
            table.HasCheckConstraint("ck_circles_description", $"char_length(description) <= {Circle.DescriptionMaxLength}");
        });
        builder.HasKey(circle => circle.Id).HasName("pk_circles");
        builder.HasOne<Member>()
            .WithMany()
            .HasForeignKey(circle => circle.OrganizerId)
            .HasConstraintName("fk_circles_organizer")
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(circle => circle.NameKey).IsUnique().HasDatabaseName("ux_circles_name_key");
        builder.HasIndex(circle => circle.OrganizerId).HasDatabaseName("ix_circles_organizer");

        builder.Property(circle => circle.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(circle => circle.OrganizerId).HasColumnName("organizer_id");
        builder.Property(circle => circle.Name).HasColumnName("name").HasMaxLength(Circle.NameMaxLength).IsRequired();
        builder.Property(circle => circle.NameKey).HasColumnName("name_key").HasMaxLength(Circle.NameMaxLength).IsRequired();
        builder.Property(circle => circle.Topic).HasColumnName("topic").HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(circle => circle.Description).HasColumnName("description").HasMaxLength(Circle.DescriptionMaxLength).IsRequired();
        builder.Property(circle => circle.CreatedAt).HasColumnName("created_at");
    }
}

internal sealed class CircleMembershipConfiguration : IEntityTypeConfiguration<CircleMembership>
{
    public void Configure(EntityTypeBuilder<CircleMembership> builder)
    {
        // The trigger trg_circle_memberships_guard keeps the organizer row the circle's organizer's, active for good.
        builder.ToTable("circle_memberships", table =>
        {
            table.HasCheckConstraint("ck_circle_memberships_role", "role IN ('organizer', 'member')");
            table.HasCheckConstraint("ck_circle_memberships_left_at", "left_at IS NULL OR left_at >= joined_at");
        });
        builder.HasKey(membership => new { membership.CircleId, membership.MemberId }).HasName("pk_circle_memberships");
        builder.HasOne<Circle>()
            .WithMany()
            .HasForeignKey(membership => membership.CircleId)
            .HasConstraintName("fk_circle_memberships_circle")
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Member>()
            .WithMany()
            .HasForeignKey(membership => membership.MemberId)
            .HasConstraintName("fk_circle_memberships_member")
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(membership => new { membership.MemberId, membership.CircleId }).HasDatabaseName("ix_circle_memberships_member");

        builder.Property(membership => membership.CircleId).HasColumnName("circle_id");
        builder.Property(membership => membership.MemberId).HasColumnName("member_id");
        builder.Property(membership => membership.Role)
            .HasColumnName("role")
            .HasConversion(role => role.ToName(), name => ParseRole(name))
            .HasMaxLength(16)
            .IsRequired();
        builder.Property(membership => membership.JoinedAt).HasColumnName("joined_at");
        builder.Property(membership => membership.LeftAt).HasColumnName("left_at");
    }

    private static CircleRole ParseRole(string name) =>
        CircleRoles.TryParse(name, out var role) ? role : throw new InvalidOperationException($"Unknown circle role '{name}' in the database.");
}

internal sealed class CircleEventConfiguration : IEntityTypeConfiguration<CircleEvent>
{
    public void Configure(EntityTypeBuilder<CircleEvent> builder)
    {
        // The deferred constraint triggers trg_event_reservations_capacity / trg_circle_events_capacity check at
        // commit that reserved_count equals the event's active reservations.
        builder.ToTable("circle_events", table =>
        {
            table.HasCheckConstraint("ck_circle_events_status", "status IN ('scheduled', 'cancelled')");
            table.HasCheckConstraint(
                "ck_circle_events_capacity",
                $"capacity BETWEEN {CircleEvent.CapacityMin} AND {CircleEvent.CapacityMax}");
            table.HasCheckConstraint("ck_circle_events_reserved", "reserved_count BETWEEN 0 AND capacity");
            table.HasCheckConstraint(
                "ck_circle_events_length",
                $"end_at - start_at BETWEEN make_interval(mins => {CircleEvent.MinutesMin}) AND make_interval(mins => {CircleEvent.MinutesMax})");
            table.HasCheckConstraint(
                "ck_circle_events_title",
                $"char_length(title) BETWEEN {CircleEvent.TitleMinLength} AND {CircleEvent.TitleMaxLength}");
            table.HasCheckConstraint("ck_circle_events_version", "version >= 1");
            table.HasCheckConstraint("ck_circle_events_cancelled_at", "(status = 'cancelled') = (cancelled_at IS NOT NULL)");
        });
        builder.HasKey(item => item.Id).HasName("pk_circle_events");
        builder.HasOne<Circle>()
            .WithMany()
            .HasForeignKey(item => item.CircleId)
            .HasConstraintName("fk_circle_events_circle")
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Member>()
            .WithMany()
            .HasForeignKey(item => item.CreatedById)
            .HasConstraintName("fk_circle_events_created_by")
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(item => new { item.CircleId, item.StartAt }).HasDatabaseName("ix_circle_events_circle_start");
        builder.HasIndex(item => item.StartAt).HasDatabaseName("ix_circle_events_start");

        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.CircleId).HasColumnName("circle_id");
        builder.Property(item => item.CreatedById).HasColumnName("created_by_id");
        builder.Property(item => item.Title).HasColumnName("title").HasMaxLength(CircleEvent.TitleMaxLength).IsRequired();
        builder.Property(item => item.Description).HasColumnName("description").HasMaxLength(CircleEvent.DescriptionMaxLength).IsRequired();
        builder.Property(item => item.StartAt).HasColumnName("start_at");
        builder.Property(item => item.EndAt).HasColumnName("end_at");
        builder.Property(item => item.Capacity).HasColumnName("capacity");
        builder.Property(item => item.ReservedCount).HasColumnName("reserved_count");
        builder.Property(item => item.Status)
            .HasColumnName("status")
            .HasConversion(status => status.ToName(), name => ParseStatus(name))
            .HasMaxLength(16)
            .IsRequired();

        // Every seat taken or given back bumps the version, so two writers never both take the last seat.
        builder.Property(item => item.Version).HasColumnName("version").IsConcurrencyToken();
        builder.Property(item => item.CreatedAt).HasColumnName("created_at");
        builder.Property(item => item.UpdatedAt).HasColumnName("updated_at");
        builder.Property(item => item.CancelledAt).HasColumnName("cancelled_at");
        builder.Ignore(item => item.SeatsLeft);
        builder.Ignore(item => item.Minutes);
    }

    private static CircleEventStatus ParseStatus(string name) =>
        CircleEventStatuses.TryParse(name, out var status) ? status : throw new InvalidOperationException($"Unknown event status '{name}' in the database.");
}

internal sealed class EventReservationConfiguration : IEntityTypeConfiguration<EventReservation>
{
    public void Configure(EntityTypeBuilder<EventReservation> builder)
    {
        // The trigger trg_event_reservations_guard only lets active circle members take a seat.
        builder.ToTable("event_reservations", table =>
            table.HasCheckConstraint("ck_event_reservations_cancelled_at", "cancelled_at IS NULL OR cancelled_at >= reserved_at"));
        builder.HasKey(reservation => new { reservation.EventId, reservation.MemberId }).HasName("pk_event_reservations");
        builder.HasOne<CircleEvent>()
            .WithMany()
            .HasForeignKey(reservation => reservation.EventId)
            .HasConstraintName("fk_event_reservations_event")
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Member>()
            .WithMany()
            .HasForeignKey(reservation => reservation.MemberId)
            .HasConstraintName("fk_event_reservations_member")
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(reservation => new { reservation.MemberId, reservation.EventId }).HasDatabaseName("ix_event_reservations_member");
        builder.HasIndex(reservation => reservation.ReservedAt).HasDatabaseName("ix_event_reservations_reserved_at");

        builder.Property(reservation => reservation.EventId).HasColumnName("event_id");
        builder.Property(reservation => reservation.MemberId).HasColumnName("member_id");
        builder.Property(reservation => reservation.ReservedAt).HasColumnName("reserved_at");
        builder.Property(reservation => reservation.CancelledAt).HasColumnName("cancelled_at");
    }
}
