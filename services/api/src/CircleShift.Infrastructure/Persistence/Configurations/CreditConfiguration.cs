using CircleShift.Domain.Credits;
using CircleShift.Domain.Members;
using CircleShift.Domain.Sessions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CircleShift.Infrastructure.Persistence.Configurations;

/// <remarks>
/// The migration adds what EF cannot express: a deferred constraint trigger
/// that refuses to commit a journal whose entries do not add up to zero (or
/// that has fewer than two), and triggers that make journals and entries
/// append-only.
/// </remarks>
internal sealed class CreditJournalConfiguration : IEntityTypeConfiguration<CreditJournal>
{
    public void Configure(EntityTypeBuilder<CreditJournal> builder)
    {
        builder.ToTable("credit_journals", table =>
        {
            table.HasCheckConstraint("ck_credit_journals_kind", "kind IN ('bootstrap_grant', 'session_settlement')");
            // Each kind names exactly what it is about: a session to settle or a member to grant.
            table.HasCheckConstraint(
                "ck_credit_journals_subject",
                "(kind = 'session_settlement' AND session_id IS NOT NULL AND grantee_id IS NULL)"
                + " OR (kind = 'bootstrap_grant' AND grantee_id IS NOT NULL AND session_id IS NULL)");
            table.HasCheckConstraint("ck_credit_journals_memo_length", $"char_length(memo) BETWEEN 1 AND {CreditJournal.MemoMaxLength}");
        });
        builder.HasKey(journal => journal.Id).HasName("pk_credit_journals");

        builder.HasOne<ExchangeSession>()
            .WithMany()
            .HasForeignKey(journal => journal.SessionId)
            .HasConstraintName("fk_credit_journals_session")
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Member>()
            .WithMany()
            .HasForeignKey(journal => journal.GranteeId)
            .HasConstraintName("fk_credit_journals_grantee")
            .OnDelete(DeleteBehavior.Restrict);

        // Exactly-once settlement: a session can be settled by one journal only.
        builder.HasIndex(journal => journal.SessionId)
            .IsUnique()
            .HasFilter("session_id IS NOT NULL")
            .HasDatabaseName("ux_credit_journals_session");

        // One bootstrap grant per member.
        builder.HasIndex(journal => journal.GranteeId)
            .IsUnique()
            .HasFilter("grantee_id IS NOT NULL")
            .HasDatabaseName("ux_credit_journals_grantee");

        builder.HasMany(journal => journal.Entries)
            .WithOne()
            .HasForeignKey(entry => entry.JournalId)
            .HasConstraintName("fk_credit_entries_journal")
            .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(journal => journal.Entries).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Property(journal => journal.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(journal => journal.Kind)
            .HasColumnName("kind")
            .HasConversion(kind => kind.ToName(), name => CreditNames.ParseKind(name))
            .HasMaxLength(32)
            .IsRequired();
        builder.Property(journal => journal.SessionId).HasColumnName("session_id");
        builder.Property(journal => journal.GranteeId).HasColumnName("grantee_id");
        builder.Property(journal => journal.Memo).HasColumnName("memo").HasMaxLength(CreditJournal.MemoMaxLength).IsRequired();
        builder.Property(journal => journal.PostedAt).HasColumnName("posted_at");
    }
}

internal sealed class CreditEntryConfiguration : IEntityTypeConfiguration<CreditEntry>
{
    public void Configure(EntityTypeBuilder<CreditEntry> builder)
    {
        builder.ToTable("credit_entries", table =>
        {
            table.HasCheckConstraint("ck_credit_entries_posting_type", "posting_type IN ('issue', 'grant', 'spend', 'earn')");
            // Only the community pool's issue entry has no member.
            table.HasCheckConstraint("ck_credit_entries_member", "(posting_type = 'issue') = (member_id IS NULL)");
            // Spending and issuing take credits away; earning and granting add them.
            table.HasCheckConstraint(
                "ck_credit_entries_sign",
                "(posting_type IN ('issue', 'spend') AND delta_minutes < 0) OR (posting_type IN ('grant', 'earn') AND delta_minutes > 0)");
        });
        builder.HasKey(entry => entry.Id).HasName("pk_credit_entries");

        builder.HasOne<Member>()
            .WithMany()
            .HasForeignKey(entry => entry.MemberId)
            .HasConstraintName("fk_credit_entries_member")
            .OnDelete(DeleteBehavior.Restrict);

        // A journal has each side once, so a retried posting cannot add a second spend or earn.
        builder.HasIndex(entry => new { entry.JournalId, entry.PostingType })
            .IsUnique()
            .HasDatabaseName("ux_credit_entries_journal_posting_type");

        // Wallet history and balances read a member's entries.
        builder.HasIndex(entry => entry.MemberId)
            .HasFilter("member_id IS NOT NULL")
            .HasDatabaseName("ix_credit_entries_member");

        builder.Property(entry => entry.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(entry => entry.JournalId).HasColumnName("journal_id");
        builder.Property(entry => entry.MemberId).HasColumnName("member_id");
        builder.Property(entry => entry.PostingType)
            .HasColumnName("posting_type")
            .HasConversion(type => type.ToName(), name => CreditNames.ParsePostingType(name))
            .HasMaxLength(16)
            .IsRequired();
        builder.Property(entry => entry.DeltaMinutes).HasColumnName("delta_minutes");
    }
}
