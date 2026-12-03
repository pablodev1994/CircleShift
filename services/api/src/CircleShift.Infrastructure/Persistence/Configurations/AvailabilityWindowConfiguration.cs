using CircleShift.Domain.Availability;
using CircleShift.Domain.Members;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CircleShift.Infrastructure.Persistence.Configurations;

internal sealed class AvailabilityWindowConfiguration : IEntityTypeConfiguration<AvailabilityWindow>
{
    public void Configure(EntityTypeBuilder<AvailabilityWindow> builder)
    {
        builder.ToTable("availability_windows", table =>
        {
            // ISO weekday: 1 = Monday … 7 = Sunday.
            table.HasCheckConstraint("ck_availability_windows_iso_day", "iso_day BETWEEN 1 AND 7");
            table.HasCheckConstraint(
                "ck_availability_windows_minutes",
                $"start_minute >= 0 AND end_minute <= {AvailabilityWindow.MinutesPerDay} AND start_minute < end_minute "
                + $"AND start_minute % {AvailabilityWindow.Step} = 0 AND end_minute % {AvailabilityWindow.Step} = 0");
        });
        builder.HasKey(window => window.Id).HasName("pk_availability_windows");

        builder.HasOne<Member>()
            .WithMany()
            .HasForeignKey(window => window.MemberId)
            .HasConstraintName("fk_availability_windows_member")
            .OnDelete(DeleteBehavior.Cascade);

        // A member's week is always read and replaced as a whole.
        builder.HasIndex(window => new { window.MemberId, window.Day, window.StartMinute })
            .IsUnique()
            .HasDatabaseName("ux_availability_windows_member_day_start");

        builder.Property(window => window.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(window => window.MemberId).HasColumnName("member_id");
        builder.Property(window => window.Day)
            .HasColumnName("iso_day")
            .HasColumnType("smallint")
            .HasConversion(day => (short)(AvailabilityWindow.MondayFirst(day) + 1), iso => (DayOfWeek)(iso % 7));
        builder.Property(window => window.StartMinute).HasColumnName("start_minute");
        builder.Property(window => window.EndMinute).HasColumnName("end_minute");
        builder.Property(window => window.TimeZoneId)
            .HasColumnName("time_zone_id")
            .HasMaxLength(Member.TimeZoneIdMaxLength)
            .IsRequired();
        builder.Ignore(window => window.Times);
    }
}
