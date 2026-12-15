using CircleShift.Domain.Members;
using CircleShift.Domain.Posts;
using CircleShift.Domain.Skills;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CircleShift.Infrastructure.Persistence.Configurations;

internal sealed class PostConfiguration : IEntityTypeConfiguration<Post>
{
    public void Configure(EntityTypeBuilder<Post> builder)
    {
        // The database repeats the domain rules so rows written outside the
        // API cannot break the feed or the lifecycle.
        builder.ToTable("posts", table =>
        {
            table.HasCheckConstraint("ck_posts_kind", "kind IN ('offer', 'request')");
            table.HasCheckConstraint("ck_posts_status", "status IN ('draft', 'published', 'archived', 'hidden')");
            table.HasCheckConstraint(
                "ck_posts_title_length",
                $"char_length(title) BETWEEN {Post.TitleMinLength} AND {Post.TitleMaxLength}");
            table.HasCheckConstraint("ck_posts_body_length", $"char_length(body) <= {Post.BodyMaxLength}");
            table.HasCheckConstraint(
                "ck_posts_session_minutes",
                $"session_minutes BETWEEN {Post.SessionMinutesMin} AND {Post.SessionMinutesMax} AND session_minutes % {Post.SessionMinutesStep} = 0");
            table.HasCheckConstraint("ck_posts_version", "version >= 1");
            // A published post always has a publish time; an archived one an archive time.
            table.HasCheckConstraint("ck_posts_published_at", "status = 'draft' OR status = 'archived' OR published_at IS NOT NULL");
            table.HasCheckConstraint("ck_posts_archived_at", "(status = 'archived') = (archived_at IS NOT NULL)");
        });
        builder.HasKey(post => post.Id).HasName("pk_posts");

        builder.HasOne<Member>()
            .WithMany()
            .HasForeignKey(post => post.AuthorId)
            .HasConstraintName("fk_posts_author")
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Skill>()
            .WithMany()
            .HasForeignKey(post => post.SkillId)
            .HasConstraintName("fk_posts_skill")
            .OnDelete(DeleteBehavior.Restrict);

        // The feed: published posts, newest first, keyset-paged on (published_at, id).
        builder.HasIndex(post => new { post.PublishedAt, post.Id })
            .IsDescending(true, true)
            .HasFilter("status = 'published'")
            .HasDatabaseName("ix_posts_published_feed");

        // Skill filters on the feed, and later matching by skill and direction.
        builder.HasIndex(post => new { post.SkillId, post.Kind })
            .HasFilter("status = 'published'")
            .HasDatabaseName("ix_posts_published_skill_kind");

        // "My posts", newest change first.
        builder.HasIndex(post => new { post.AuthorId, post.UpdatedAt }).HasDatabaseName("ix_posts_author_updated");

        builder.Property(post => post.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(post => post.AuthorId).HasColumnName("author_id");
        builder.Property(post => post.Kind)
            .HasColumnName("kind")
            .HasConversion(kind => kind.ToName(), name => ParseKind(name))
            .HasMaxLength(16)
            .IsRequired();
        builder.Property(post => post.SkillId).HasColumnName("skill_id");
        builder.Property(post => post.Title).HasColumnName("title").HasMaxLength(Post.TitleMaxLength).IsRequired();
        builder.Property(post => post.Body).HasColumnName("body").HasMaxLength(Post.BodyMaxLength).IsRequired();
        builder.Property(post => post.SessionMinutes).HasColumnName("session_minutes");
        builder.Property(post => post.Status)
            .HasColumnName("status")
            .HasConversion(status => status.ToName(), name => ParseStatus(name))
            .HasMaxLength(16)
            .IsRequired();

        // Optimistic concurrency: an UPDATE only lands if the row still has the version that was read.
        builder.Property(post => post.Version).HasColumnName("version").IsConcurrencyToken();
        builder.Property(post => post.CreatedAt).HasColumnName("created_at");
        builder.Property(post => post.UpdatedAt).HasColumnName("updated_at");
        builder.Property(post => post.PublishedAt).HasColumnName("published_at");
        builder.Property(post => post.ArchivedAt).HasColumnName("archived_at");
    }

    private static PostKind ParseKind(string name) =>
        PostKinds.TryParse(name, out var kind) ? kind : throw new InvalidOperationException($"Unknown post kind '{name}' in the database.");

    private static PostStatus ParseStatus(string name) =>
        PostStatuses.TryParse(name, out var status) ? status : throw new InvalidOperationException($"Unknown post status '{name}' in the database.");
}
