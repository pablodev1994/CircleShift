using CircleShift.Domain.Members;
using CircleShift.Domain.Moderation;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CircleShift.Infrastructure.Persistence.Configurations;

internal sealed class ModerationCaseConfiguration : IEntityTypeConfiguration<ModerationCase>
{
    public void Configure(EntityTypeBuilder<ModerationCase> builder)
    {
        builder.ToTable("moderation_cases", table =>
        {
            table.HasCheckConstraint("ck_moderation_cases_target_kind", $"target_kind IN ({Names(Enum.GetValues<ModerationTargetKind>().Select(kind => kind.ToName()))})");
            table.HasCheckConstraint("ck_moderation_cases_status", $"status IN ({Names(Enum.GetValues<CaseStatus>().Select(status => status.ToName()))})");
            table.HasCheckConstraint(
                "ck_moderation_cases_disposition",
                $"disposition IS NULL OR disposition IN ({Names(Enum.GetValues<Disposition>().Select(disposition => disposition.ToName()))})");
            table.HasCheckConstraint("ck_moderation_cases_classifier_status", "classifier_status IN ('ok', 'unavailable', 'off')");
            table.HasCheckConstraint("ck_moderation_cases_report_count", "report_count >= 0");
            table.HasCheckConstraint("ck_moderation_cases_evidence_length", $"char_length(evidence) <= {ModerationText.MaxLength}");

            // A decision is recorded whole (outcome, reason, moderator, time, policy) exactly when the case left "open".
            table.HasCheckConstraint(
                "ck_moderation_cases_decision",
                "(status = 'open') = (decided_at IS NULL) AND (decided_at IS NULL) = (disposition IS NULL) "
                + "AND (decided_at IS NULL) = (decided_by_id IS NULL) AND (decided_at IS NULL) = (decision_reason IS NULL) "
                + "AND (decided_at IS NULL) = (decision_policy_version IS NULL)");
            table.HasCheckConstraint(
                "ck_moderation_cases_reason",
                $"decision_reason IS NULL OR decision_reason IN ({Names([ModerationPolicy.NoViolation, .. ModerationPolicy.ReportReasons])})");
            table.HasCheckConstraint(
                "ck_moderation_cases_no_action_reason",
                $"disposition IS NULL OR ((disposition = 'no_action') = (decision_reason = '{ModerationPolicy.NoViolation}'))");
            table.HasCheckConstraint("ck_moderation_cases_hidden_posts_only", "disposition IS DISTINCT FROM 'content_hidden' OR target_kind = 'post'");
            table.HasCheckConstraint("ck_moderation_cases_not_own_case", "decided_by_id IS NULL OR decided_by_id <> subject_id");
        });
        builder.HasKey(@case => @case.Id).HasName("pk_moderation_cases");

        // At most one open case per target; a parallel first report loses here and joins the winner.
        builder.HasIndex(@case => new { @case.TargetKind, @case.TargetId })
            .IsUnique()
            .HasFilter("status = 'open'")
            .HasDatabaseName("ux_moderation_cases_open_target");
        builder.HasIndex(@case => new { @case.Status, @case.OpenedAt }).HasDatabaseName("ix_moderation_cases_status_opened_at");
        builder.HasIndex(@case => @case.SubjectId).HasDatabaseName("ix_moderation_cases_subject_id");

        builder.HasOne<Member>()
            .WithMany()
            .HasForeignKey(@case => @case.SubjectId)
            .HasConstraintName("fk_moderation_cases_subject")
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Member>()
            .WithMany()
            .HasForeignKey(@case => @case.DecidedById)
            .HasConstraintName("fk_moderation_cases_decided_by")
            .OnDelete(DeleteBehavior.Restrict);

        builder.Property(@case => @case.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(@case => @case.TargetKind)
            .HasColumnName("target_kind")
            .HasMaxLength(20)
            .HasConversion(kind => kind.ToName(), name => ParseTarget(name));
        builder.Property(@case => @case.TargetId).HasColumnName("target_id");
        builder.Property(@case => @case.SubjectId).HasColumnName("subject_id");
        builder.Property(@case => @case.Status)
            .HasColumnName("status")
            .HasMaxLength(20)
            .HasConversion(status => status.ToName(), name => ParseStatus(name));
        builder.Property(@case => @case.Evidence).HasColumnName("evidence").IsRequired();
        builder.Property(@case => @case.PolicyVersion).HasColumnName("policy_version").HasMaxLength(40).IsRequired();
        builder.Property(@case => @case.ReportCount).HasColumnName("report_count");
        builder.Property(@case => @case.ClassifierStatus).HasColumnName("classifier_status").HasMaxLength(20).IsRequired();
        builder.Property(@case => @case.ClassifierModel).HasColumnName("classifier_model").HasMaxLength(160);
        builder.Property(@case => @case.Version).HasColumnName("version").IsConcurrencyToken();
        builder.Property(@case => @case.OpenedAt).HasColumnName("opened_at");
        builder.Property(@case => @case.LastReportedAt).HasColumnName("last_reported_at");
        builder.Property(@case => @case.UpdatedAt).HasColumnName("updated_at");
        builder.Property(@case => @case.Disposition)
            .HasColumnName("disposition")
            .HasMaxLength(20)
            .HasConversion(disposition => disposition!.Value.ToName(), name => ParseDisposition(name));
        builder.Property(@case => @case.DecisionReason).HasColumnName("decision_reason").HasMaxLength(30);
        builder.Property(@case => @case.DecisionNote).HasColumnName("decision_note").HasMaxLength(ModerationCase.NoteMaxLength);
        builder.Property(@case => @case.DecidedById).HasColumnName("decided_by_id");
        builder.Property(@case => @case.DecidedAt).HasColumnName("decided_at");
        builder.Property(@case => @case.DecisionPolicyVersion).HasColumnName("decision_policy_version").HasMaxLength(40);
    }

    internal static string Names(IEnumerable<string> names) => string.Join(", ", names.Select(name => $"'{name}'"));

    private static ModerationTargetKind ParseTarget(string name) =>
        ModerationNames.TryParseTarget(name, out var kind) ? kind : throw new InvalidOperationException($"Unknown target kind '{name}' in the database.");

    private static CaseStatus ParseStatus(string name) =>
        ModerationNames.TryParseStatus(name, out var status) ? status : throw new InvalidOperationException($"Unknown case status '{name}' in the database.");

    private static Disposition? ParseDisposition(string name) =>
        ModerationNames.TryParseDisposition(name, out var disposition) ? disposition : throw new InvalidOperationException($"Unknown disposition '{name}' in the database.");
}

internal sealed class ModerationReportConfiguration : IEntityTypeConfiguration<ModerationReport>
{
    public void Configure(EntityTypeBuilder<ModerationReport> builder)
    {
        builder.ToTable("moderation_reports", table =>
        {
            table.HasCheckConstraint("ck_moderation_reports_reason", $"reason IN ({ModerationCaseConfiguration.Names(ModerationPolicy.ReportReasons)})");
            table.HasCheckConstraint("ck_moderation_reports_other_note", "reason <> 'other' OR note IS NOT NULL");
        });
        builder.HasKey(report => report.Id).HasName("pk_moderation_reports");

        // One report per reporter and case; a repeat returns the first.
        builder.HasIndex(report => new { report.CaseId, report.ReporterId }).IsUnique().HasDatabaseName("ux_moderation_reports_case_reporter");

        // The daily report limit counts a reporter's recent reports.
        builder.HasIndex(report => new { report.ReporterId, report.CreatedAt }).HasDatabaseName("ix_moderation_reports_reporter_created_at");

        builder.HasOne<ModerationCase>()
            .WithMany()
            .HasForeignKey(report => report.CaseId)
            .HasConstraintName("fk_moderation_reports_case")
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Member>()
            .WithMany()
            .HasForeignKey(report => report.ReporterId)
            .HasConstraintName("fk_moderation_reports_reporter")
            .OnDelete(DeleteBehavior.Cascade);

        builder.Property(report => report.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(report => report.CaseId).HasColumnName("case_id");
        builder.Property(report => report.ReporterId).HasColumnName("reporter_id");
        builder.Property(report => report.Reason).HasColumnName("reason").HasMaxLength(30).IsRequired();
        builder.Property(report => report.Note).HasColumnName("note").HasMaxLength(ModerationReport.NoteMaxLength);
        builder.Property(report => report.PolicyVersion).HasColumnName("policy_version").HasMaxLength(40).IsRequired();
        builder.Property(report => report.CreatedAt).HasColumnName("created_at");
    }
}

internal sealed class ModerationSuggestionConfiguration : IEntityTypeConfiguration<ModerationSuggestion>
{
    public void Configure(EntityTypeBuilder<ModerationSuggestion> builder)
    {
        builder.ToTable("moderation_suggestions", table =>
        {
            table.HasCheckConstraint("ck_moderation_suggestions_label", $"label IN ({ModerationCaseConfiguration.Names(ModerationPolicy.SuggestionLabels)})");
            table.HasCheckConstraint("ck_moderation_suggestions_span", "span_start >= 0 AND span_length > 0");
            table.HasCheckConstraint("ck_moderation_suggestions_confidence", "confidence IS NULL OR (confidence >= 0 AND confidence <= 1)");
        });
        builder.HasKey(suggestion => suggestion.Id).HasName("pk_moderation_suggestions");
        builder.HasIndex(suggestion => suggestion.CaseId).HasDatabaseName("ix_moderation_suggestions_case_id");
        builder.HasOne<ModerationCase>()
            .WithMany()
            .HasForeignKey(suggestion => suggestion.CaseId)
            .HasConstraintName("fk_moderation_suggestions_case")
            .OnDelete(DeleteBehavior.Cascade);

        builder.Property(suggestion => suggestion.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(suggestion => suggestion.CaseId).HasColumnName("case_id");
        builder.Property(suggestion => suggestion.Source).HasColumnName("source").HasMaxLength(160).IsRequired();
        builder.Property(suggestion => suggestion.Label).HasColumnName("label").HasMaxLength(30).IsRequired();
        builder.Property(suggestion => suggestion.Confidence).HasColumnName("confidence");
        builder.Property(suggestion => suggestion.Start).HasColumnName("span_start");
        builder.Property(suggestion => suggestion.Length).HasColumnName("span_length");
    }
}

internal sealed class ModerationAppealConfiguration : IEntityTypeConfiguration<ModerationAppeal>
{
    public void Configure(EntityTypeBuilder<ModerationAppeal> builder)
    {
        builder.ToTable("moderation_appeals", table =>
        {
            table.HasCheckConstraint("ck_moderation_appeals_status", $"status IN ({ModerationCaseConfiguration.Names(Enum.GetValues<AppealStatus>().Select(status => status.ToName()))})");
            table.HasCheckConstraint(
                "ck_moderation_appeals_statement",
                $"char_length(statement) BETWEEN {ModerationAppeal.StatementMinLength} AND {ModerationAppeal.StatementMaxLength}");
            table.HasCheckConstraint(
                "ck_moderation_appeals_decision",
                "(status = 'pending') = (decided_at IS NULL) AND (decided_at IS NULL) = (decided_by_id IS NULL) "
                + "AND (decided_at IS NULL) = (decision_note IS NULL)");
        });
        builder.HasKey(appeal => appeal.Id).HasName("pk_moderation_appeals");

        // Every decision can be appealed once.
        builder.HasIndex(appeal => appeal.CaseId).IsUnique().HasDatabaseName("ux_moderation_appeals_case_id");
        builder.HasOne<ModerationCase>()
            .WithMany()
            .HasForeignKey(appeal => appeal.CaseId)
            .HasConstraintName("fk_moderation_appeals_case")
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Member>()
            .WithMany()
            .HasForeignKey(appeal => appeal.AppellantId)
            .HasConstraintName("fk_moderation_appeals_appellant")
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Member>()
            .WithMany()
            .HasForeignKey(appeal => appeal.DecidedById)
            .HasConstraintName("fk_moderation_appeals_decided_by")
            .OnDelete(DeleteBehavior.Restrict);

        builder.Property(appeal => appeal.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(appeal => appeal.CaseId).HasColumnName("case_id");
        builder.Property(appeal => appeal.AppellantId).HasColumnName("appellant_id");
        builder.Property(appeal => appeal.Statement).HasColumnName("statement").HasMaxLength(ModerationAppeal.StatementMaxLength).IsRequired();
        builder.Property(appeal => appeal.Status)
            .HasColumnName("status")
            .HasMaxLength(20)
            .HasConversion(status => status.ToName(), name => ParseStatus(name));
        builder.Property(appeal => appeal.CreatedAt).HasColumnName("created_at");
        builder.Property(appeal => appeal.DecidedById).HasColumnName("decided_by_id");
        builder.Property(appeal => appeal.DecidedAt).HasColumnName("decided_at");
        builder.Property(appeal => appeal.DecisionNote).HasColumnName("decision_note").HasMaxLength(ModerationCase.NoteMaxLength);
    }

    private static AppealStatus ParseStatus(string name) =>
        ModerationNames.TryParseAppealStatus(name, out var status) ? status : throw new InvalidOperationException($"Unknown appeal status '{name}' in the database.");
}
