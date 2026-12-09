using System.Buffers.Text;
using System.Globalization;
using System.Text;
using CircleShift.Application.Abstractions;
using CircleShift.Domain;
using CircleShift.Domain.Members;
using CircleShift.Domain.Posts;
using CircleShift.Domain.Skills;
using CircleShift.Infrastructure.Embeddings;
using CircleShift.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CircleShift.Infrastructure.Posts;

/// <summary>
/// Offers and requests. Members only ever change their own posts; anyone
/// else's post answers "not found". Published posts are visible under the same
/// rules as their author's profile (see <see cref="Readable"/>), applied in the
/// database query.
/// </summary>
public sealed class PostService(CircleShiftDbContext db, IClock clock, ILogger<PostService> logger)
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 50;
    public const int MaxSearchLength = 100;

    /// <summary>Drafts plus published posts one member may hold at once; archived ones do not count.</summary>
    public const int MaxOpenPostsPerMember = 50;

    public async Task<PostView> CreateAsync(Guid authorId, PostDraft draft, bool publish, CancellationToken cancellationToken = default)
    {
        var skill = await RequireSkillAsync(draft.SkillSlug, cancellationToken);
        var openPosts = await db.Posts.CountAsync(
            post => post.AuthorId == authorId && post.Status != PostStatus.Archived,
            cancellationToken);
        if (openPosts >= MaxOpenPostsPerMember)
        {
            throw new DomainException(
                "post.limit_reached",
                $"You can have up to {MaxOpenPostsPerMember} drafts and published posts. Archive one first.");
        }

        var now = clock.UtcNow;
        var post = Post.Draft(Guid.NewGuid(), authorId, draft.ToContent(skill.Id), now);
        if (publish)
        {
            await RequireVisibleAuthorAsync(authorId, cancellationToken);
            post.Publish(post.Version, now);
        }

        db.Posts.Add(post);
        if (publish)
        {
            await EmbeddingOutbox.EnqueueAsync(db, post, now, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Member {AuthorId} created {Status} post {PostId}", authorId, post.Status.ToName(), post.Id);
        return await RequireOwnViewAsync(authorId, post.Id, cancellationToken);
    }

    public async Task<PostView> EditAsync(Guid authorId, Guid postId, int expectedVersion, PostDraft draft, CancellationToken cancellationToken = default)
    {
        var post = await RequireOwnAsync(authorId, postId, cancellationToken);
        var skill = await RequireSkillAsync(draft.SkillSlug, cancellationToken);
        var now = clock.UtcNow;
        post.Edit(expectedVersion, draft.ToContent(skill.Id), now);
        if (post.Status == PostStatus.Published)
        {
            await EmbeddingOutbox.EnqueueAsync(db, post, now, cancellationToken);
        }

        await SaveAsync(cancellationToken);
        return await RequireOwnViewAsync(authorId, post.Id, cancellationToken);
    }

    public async Task<PostView> PublishAsync(Guid authorId, Guid postId, int expectedVersion, CancellationToken cancellationToken = default)
    {
        var post = await RequireOwnAsync(authorId, postId, cancellationToken);
        await RequireVisibleAuthorAsync(authorId, cancellationToken);
        var now = clock.UtcNow;
        post.Publish(expectedVersion, now);
        await EmbeddingOutbox.EnqueueAsync(db, post, now, cancellationToken);
        await SaveAsync(cancellationToken);
        logger.LogInformation("Member {AuthorId} published post {PostId}", authorId, post.Id);
        return await RequireOwnViewAsync(authorId, post.Id, cancellationToken);
    }

    public async Task<PostView> ArchiveAsync(Guid authorId, Guid postId, int expectedVersion, CancellationToken cancellationToken = default)
    {
        var post = await RequireOwnAsync(authorId, postId, cancellationToken);
        var now = clock.UtcNow;
        var wasPublished = post.Status == PostStatus.Published;
        post.Archive(expectedVersion, now);
        if (wasPublished)
        {
            // The worker removes the archived post's vectors.
            await EmbeddingOutbox.EnqueueAsync(db, post, now, cancellationToken);
        }

        await SaveAsync(cancellationToken);
        logger.LogInformation("Member {AuthorId} archived post {PostId}", authorId, post.Id);
        return await RequireOwnViewAsync(authorId, post.Id, cancellationToken);
    }

    /// <summary>
    /// One post as <paramref name="viewerId"/> may see it: their own in any
    /// status, otherwise only a published post whose author they may see.
    /// </summary>
    public async Task<PostView?> FindAsync(Guid? viewerId, Guid postId, CancellationToken cancellationToken = default) =>
        (await ToViewsAsync(Readable(viewerId).Where(post => post.Id == postId), cancellationToken)).SingleOrDefault();

    /// <summary>The caller's own posts in every status (or one), most recently changed first.</summary>
    public async Task<OwnPostsPage> ListOwnAsync(Guid authorId, PostStatus? status, int? limit, int? offset, CancellationToken cancellationToken = default)
    {
        var take = limit ?? DefaultPageSize;
        var skip = offset ?? 0;
        if (take is < 1 or > MaxPageSize || skip < 0)
        {
            throw new DomainException("posts.paging_invalid", $"Use a limit of 1-{MaxPageSize} and an offset of 0 or more.");
        }

        var posts = db.Posts.AsNoTracking().Where(post => post.AuthorId == authorId);
        if (status is { } wanted)
        {
            posts = posts.Where(post => post.Status == wanted);
        }

        var total = await posts.CountAsync(cancellationToken);
        var items = await ToViewsAsync(
            posts.OrderByDescending(post => post.UpdatedAt).ThenByDescending(post => post.Id).Skip(skip).Take(take),
            cancellationToken);
        return new OwnPostsPage(items, total, take, skip);
    }

    /// <summary>
    /// The public board: published posts the viewer may see, newest first,
    /// keyset-paged so new posts never shift later pages.
    /// </summary>
    public async Task<FeedPage> SearchAsync(Guid? viewerId, FeedQuery query, CancellationToken cancellationToken = default)
    {
        var take = query.Limit ?? DefaultPageSize;
        if (take is < 1 or > MaxPageSize)
        {
            throw new DomainException("posts.paging_invalid", $"Use a limit of 1-{MaxPageSize}.");
        }

        var posts = Readable(viewerId).Where(post => post.Status == PostStatus.Published);

        if (query.Kind is { } kind)
        {
            posts = posts.Where(post => post.Kind == kind);
        }

        if (!string.IsNullOrWhiteSpace(query.SkillSlug))
        {
            var slug = query.SkillSlug.Trim();
            posts = posts.Where(post => db.Skills.Any(skill => skill.Id == post.SkillId && skill.Slug == slug));
        }

        if (query.Category is { } category)
        {
            posts = posts.Where(post => db.Skills.Any(skill => skill.Id == post.SkillId && skill.Category == category));
        }

        var text = query.Text?.Trim();
        if (!string.IsNullOrEmpty(text))
        {
            if (text.Length > MaxSearchLength)
            {
                throw new DomainException("posts.query_too_long", $"Search text can be up to {MaxSearchLength} characters.");
            }

            // string.Contains is translated with LIKE wildcards escaped, so "%"
            // and "_" match themselves rather than everything.
            var lowered = text.ToLowerInvariant();
            posts = posts.Where(post => post.Title.ToLower().Contains(lowered) || post.Body.ToLower().Contains(lowered));
        }

        if (query.Cursor is not null)
        {
            var (publishedAt, id) = FeedCursor.Decode(query.Cursor);
            posts = posts.Where(post =>
                post.PublishedAt < publishedAt
                || (post.PublishedAt == publishedAt && post.Id.CompareTo(id) < 0));
        }

        var items = await ToViewsAsync(
            posts.OrderByDescending(post => post.PublishedAt).ThenByDescending(post => post.Id).Take(take + 1),
            cancellationToken);

        string? next = null;
        if (items.Count > take)
        {
            items.RemoveAt(take);
            var last = items[^1];
            next = FeedCursor.Encode(last.PublishedAt!.Value, last.Id);
        }

        return new FeedPage(items, take, next);
    }

    /// <summary>
    /// Posts <paramref name="viewerId"/> may read: their own in any status;
    /// otherwise posts whose author's profile they may see — public authors
    /// for visitors; for members, any author whose profile is not hidden,
    /// unless either side blocked the other.
    /// </summary>
    private IQueryable<Post> Readable(Guid? viewerId)
    {
        var posts = db.Posts.AsNoTracking();
        if (viewerId is not { } viewer)
        {
            return posts.Where(post =>
                post.Status == PostStatus.Published
                && db.Members.Any(author => author.Id == post.AuthorId && author.Visibility == ProfileVisibility.Public));
        }

        return posts.Where(post =>
            post.AuthorId == viewer
            || (post.Status == PostStatus.Published
                && db.Members.Any(author => author.Id == post.AuthorId && author.Visibility != ProfileVisibility.Hidden)
                && !db.MemberBlocks.Any(block =>
                    (block.BlockerId == viewer && block.BlockedId == post.AuthorId)
                    || (block.BlockerId == post.AuthorId && block.BlockedId == viewer))));
    }

    /// <summary>
    /// Loads already filtered, ordered and paged posts, then their authors and
    /// skills, keeping the database order. Three plain queries instead of one
    /// projection, so filters and ordering stay on the post columns.
    /// </summary>
    private async Task<List<PostView>> ToViewsAsync(IQueryable<Post> posts, CancellationToken cancellationToken)
    {
        var page = await posts.ToListAsync(cancellationToken);
        if (page.Count == 0)
        {
            return [];
        }

        var authorIds = page.Select(post => post.AuthorId).Distinct().ToList();
        var skillIds = page.Select(post => post.SkillId).Distinct().ToList();
        var authors = await db.Members.AsNoTracking()
            .Where(member => authorIds.Contains(member.Id))
            .ToDictionaryAsync(member => member.Id, member => member.DisplayName, cancellationToken);
        var skills = await db.Skills.AsNoTracking()
            .Where(skill => skillIds.Contains(skill.Id))
            .ToDictionaryAsync(skill => skill.Id, cancellationToken);

        return [.. page.Select(post =>
        {
            var skill = skills[post.SkillId];
            return new PostView(
                post.Id,
                post.Kind,
                post.Status,
                post.Title,
                post.Body,
                post.SessionMinutes,
                post.Version,
                new PostAuthor(post.AuthorId, authors[post.AuthorId]),
                new PostSkill(skill.Id, skill.Slug, skill.Name, skill.Category),
                post.CreatedAt,
                post.UpdatedAt,
                post.PublishedAt,
                post.ArchivedAt);
        })];
    }

    private async Task<Post> RequireOwnAsync(Guid authorId, Guid postId, CancellationToken cancellationToken) =>
        await db.Posts.SingleOrDefaultAsync(post => post.Id == postId && post.AuthorId == authorId, cancellationToken)
        ?? throw new DomainException("post.not_found", "No post with this id.");

    private async Task<PostView> RequireOwnViewAsync(Guid authorId, Guid postId, CancellationToken cancellationToken) =>
        (await ToViewsAsync(db.Posts.AsNoTracking().Where(post => post.Id == postId && post.AuthorId == authorId), cancellationToken)).Single();

    private async Task<Skill> RequireSkillAsync(string? slug, CancellationToken cancellationToken)
    {
        var trimmed = slug?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            throw new DomainException("post.skill_required", "Choose a skill from the catalog.");
        }

        return await db.Skills.AsNoTracking().SingleOrDefaultAsync(skill => skill.Slug == trimmed, cancellationToken)
            ?? throw new DomainException("post.skill_unknown", "That skill is not in the catalog.");
    }

    /// <summary>Publishing shows the author's name, so it needs a profile other members can see.</summary>
    private async Task RequireVisibleAuthorAsync(Guid authorId, CancellationToken cancellationToken)
    {
        var visibility = await db.Members.AsNoTracking()
            .Where(member => member.Id == authorId)
            .Select(member => (ProfileVisibility?)member.Visibility)
            .SingleOrDefaultAsync(cancellationToken);
        if (visibility is null or ProfileVisibility.Hidden)
        {
            throw new DomainException(
                "post.profile_hidden",
                "Your profile is hidden. Make it visible to members before publishing.");
        }
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another request changed the row between our read and our write.
            db.ChangeTracker.Clear();
            throw new DomainException("post.stale_version", "This post changed since you loaded it. Reload and try again.");
        }
    }
}

/// <summary>The editable fields as the API receives them: the skill by catalog slug.</summary>
public sealed record PostDraft(PostKind Kind, string? SkillSlug, string Title, string? Body, int SessionMinutes)
{
    public PostContent ToContent(Guid skillId) => new(Kind, skillId, Title, Body, SessionMinutes);
}

public sealed record PostAuthor(Guid Id, string DisplayName);

public sealed record PostSkill(Guid Id, string Slug, string Name, SkillCategory Category);

public sealed record PostView(
    Guid Id,
    PostKind Kind,
    PostStatus Status,
    string Title,
    string Body,
    int SessionMinutes,
    int Version,
    PostAuthor Author,
    PostSkill Skill,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? PublishedAt,
    DateTimeOffset? ArchivedAt);

public sealed record FeedQuery(
    PostKind? Kind = null,
    string? SkillSlug = null,
    SkillCategory? Category = null,
    string? Text = null,
    string? Cursor = null,
    int? Limit = null);

public sealed record FeedPage(IReadOnlyList<PostView> Items, int Limit, string? NextCursor);

public sealed record OwnPostsPage(IReadOnlyList<PostView> Items, int Total, int Limit, int Offset);

/// <summary>
/// Opaque feed position: the last item's publish time (UTC ticks) and id,
/// base64url-encoded. Clients pass it back unchanged.
/// </summary>
public static class FeedCursor
{
    public static string Encode(DateTimeOffset publishedAt, Guid id) =>
        Base64Url.EncodeToString(Encoding.ASCII.GetBytes(
            $"{publishedAt.UtcTicks.ToString(CultureInfo.InvariantCulture)}:{id:N}"));

    public static (DateTimeOffset PublishedAt, Guid Id) Decode(string cursor)
    {
        try
        {
            var text = Encoding.ASCII.GetString(Base64Url.DecodeFromChars(cursor));
            var parts = text.Split(':');
            if (parts.Length == 2
                && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                && ticks is > 0 and <= 3155378975999999999
                && Guid.TryParseExact(parts[1], "N", out var id))
            {
                return (new DateTimeOffset(ticks, TimeSpan.Zero), id);
            }
        }
        catch (FormatException)
        {
        }

        throw new DomainException("posts.cursor_invalid", "This page link is no longer valid. Start from the first page.");
    }
}
