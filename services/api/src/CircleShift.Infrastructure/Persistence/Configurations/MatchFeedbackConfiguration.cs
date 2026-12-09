using CircleShift.Domain.Matching;
using CircleShift.Domain.Members;
using CircleShift.Domain.Posts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CircleShift.Infrastructure.Persistence.Configurations;

internal sealed class MatchFeedbackConfiguration : IEntityTypeConfiguration<MatchFeedback>
{
    public void Configure(EntityTypeBuilder<MatchFeedback> builder)
    {
        var reasons = string.Join(", ", MatchFeedbackReasons.All.Select(reason => $"'{reason}'"));
        builder.ToTable("match_feedback", table =>
        {
            table.HasCheckConstraint(
                "ck_match_feedback_verdict",
                $"verdict IN ('{MatchVerdictNames.Helpful}', '{MatchVerdictNames.NotRelevant}')");
            table.HasCheckConstraint(
                "ck_match_feedback_reason",
                $"reason IS NULL OR (verdict = '{MatchVerdictNames.NotRelevant}' AND reason IN ({reasons}))");
            table.HasCheckConstraint("ck_match_feedback_score", "score >= 0 AND score <= 1");
            table.HasCheckConstraint("ck_match_feedback_rank", "rank >= 1");
            table.HasCheckConstraint("ck_match_feedback_other_post", "post_id <> candidate_post_id");
            table.HasCheckConstraint("ck_match_feedback_model_version", "char_length(model_version) > 0");
        });

        // One verdict per member, own post and suggested post; a new verdict replaces it.
        builder.HasKey(feedback => new { feedback.MemberId, feedback.PostId, feedback.CandidatePostId })
            .HasName("pk_match_feedback");
        builder.HasIndex(feedback => feedback.PostId).HasDatabaseName("ix_match_feedback_post_id");
        builder.HasIndex(feedback => feedback.CandidatePostId).HasDatabaseName("ix_match_feedback_candidate_post_id");

        builder.HasOne<Member>()
            .WithMany()
            .HasForeignKey(feedback => feedback.MemberId)
            .HasConstraintName("fk_match_feedback_member")
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Post>()
            .WithMany()
            .HasForeignKey(feedback => feedback.PostId)
            .HasConstraintName("fk_match_feedback_post")
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Post>()
            .WithMany()
            .HasForeignKey(feedback => feedback.CandidatePostId)
            .HasConstraintName("fk_match_feedback_candidate_post")
            .OnDelete(DeleteBehavior.Cascade);

        builder.Property(feedback => feedback.MemberId).HasColumnName("member_id");
        builder.Property(feedback => feedback.PostId).HasColumnName("post_id");
        builder.Property(feedback => feedback.CandidatePostId).HasColumnName("candidate_post_id");
        builder.Property(feedback => feedback.Verdict)
            .HasColumnName("verdict")
            .HasMaxLength(20)
            .HasConversion(verdict => verdict.ToName(), name => MatchVerdictNames.Parse(name))
            .IsRequired();
        builder.Property(feedback => feedback.Reason).HasColumnName("reason").HasMaxLength(30);
        builder.Property(feedback => feedback.ModelVersion)
            .HasColumnName("model_version")
            .HasMaxLength(MatchFeedback.ModelVersionMaxLength)
            .IsRequired();
        builder.Property(feedback => feedback.Score).HasColumnName("score");
        builder.Property(feedback => feedback.Rank).HasColumnName("rank");
        builder.Property(feedback => feedback.CreatedAt).HasColumnName("created_at");
        builder.Property(feedback => feedback.UpdatedAt).HasColumnName("updated_at");
    }
}
