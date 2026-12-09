using CircleShift.Domain.Matching;
using CircleShift.Domain.Posts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CircleShift.Infrastructure.Persistence.Configurations;

internal sealed class PostEmbeddingConfiguration : IEntityTypeConfiguration<PostEmbedding>
{
    public void Configure(EntityTypeBuilder<PostEmbedding> builder)
    {
        // One vector per post and model version. Stored as real[] and compared
        // in .NET over the bounded candidate set (≤ 200 posts); a pgvector
        // column and ANN index come when retrieval itself becomes semantic.
        builder.ToTable("post_embeddings", table =>
        {
            table.HasCheckConstraint(
                "ck_post_embeddings_dimensions",
                $"cardinality(vector) BETWEEN 1 AND {PostEmbedding.MaxDimensions}");
            table.HasCheckConstraint("ck_post_embeddings_content_hash", "content_hash ~ '^[0-9a-f]{64}$'");
            table.HasCheckConstraint("ck_post_embeddings_model_version", "char_length(model_version) > 0");
        });
        builder.HasKey(embedding => new { embedding.PostId, embedding.ModelVersion }).HasName("pk_post_embeddings");
        builder.HasOne<Post>()
            .WithMany()
            .HasForeignKey(embedding => embedding.PostId)
            .HasConstraintName("fk_post_embeddings_post")
            .OnDelete(DeleteBehavior.Cascade);

        builder.Property(embedding => embedding.PostId).HasColumnName("post_id");
        builder.Property(embedding => embedding.ModelVersion)
            .HasColumnName("model_version")
            .HasMaxLength(PostEmbedding.ModelVersionMaxLength)
            .IsRequired();
        builder.Property(embedding => embedding.ContentHash)
            .HasColumnName("content_hash")
            .HasMaxLength(PostEmbedding.ContentHashLength)
            .IsFixedLength()
            .IsRequired();
        builder.Property(embedding => embedding.Vector).HasColumnName("vector").HasColumnType("real[]").IsRequired();
        builder.Property(embedding => embedding.EmbeddedAt).HasColumnName("embedded_at");
    }
}

internal sealed class EmbeddingJobConfiguration : IEntityTypeConfiguration<EmbeddingJob>
{
    public void Configure(EntityTypeBuilder<EmbeddingJob> builder)
    {
        builder.ToTable("embedding_jobs", table =>
        {
            table.HasCheckConstraint("ck_embedding_jobs_status", "status IN ('pending', 'done', 'skipped', 'failed')");
            table.HasCheckConstraint("ck_embedding_jobs_completed_at", "(status = 'pending') = (completed_at IS NULL)");
            table.HasCheckConstraint("ck_embedding_jobs_attempts", "attempts >= 0");
            table.HasCheckConstraint("ck_embedding_jobs_content_hash", "content_hash ~ '^[0-9a-f]{64}$'");
            table.HasCheckConstraint("ck_embedding_jobs_failed_error", "status <> 'failed' OR last_error IS NOT NULL");
        });
        builder.HasKey(job => job.Id).HasName("pk_embedding_jobs");
        builder.HasOne<Post>()
            .WithMany()
            .HasForeignKey(job => job.PostId)
            .HasConstraintName("fk_embedding_jobs_post")
            .OnDelete(DeleteBehavior.Cascade);

        // Dedupe: one pending job per post and text.
        builder.HasIndex(job => new { job.PostId, job.ContentHash })
            .IsUnique()
            .HasFilter("status = 'pending'")
            .HasDatabaseName("ux_embedding_jobs_pending_post_hash");

        // The worker's claim query: due pending jobs, oldest first.
        builder.HasIndex(job => new { job.NextAttemptAt, job.Id })
            .HasFilter("status = 'pending'")
            .HasDatabaseName("ix_embedding_jobs_pending_due");

        builder.Property(job => job.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(job => job.PostId).HasColumnName("post_id");
        builder.Property(job => job.ContentHash)
            .HasColumnName("content_hash")
            .HasMaxLength(PostEmbedding.ContentHashLength)
            .IsFixedLength()
            .IsRequired();
        builder.Property(job => job.Status)
            .HasColumnName("status")
            .HasConversion(status => status.ToName(), name => EmbeddingJobStatusNames.Parse(name))
            .HasMaxLength(16)
            .IsRequired();
        builder.Property(job => job.Attempts).HasColumnName("attempts");
        builder.Property(job => job.CreatedAt).HasColumnName("created_at");
        builder.Property(job => job.NextAttemptAt).HasColumnName("next_attempt_at");
        builder.Property(job => job.CompletedAt).HasColumnName("completed_at");
        builder.Property(job => job.LastError).HasColumnName("last_error").HasMaxLength(EmbeddingJob.ErrorCodeMaxLength);
    }
}
