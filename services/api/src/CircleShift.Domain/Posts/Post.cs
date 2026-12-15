namespace CircleShift.Domain.Posts;

/// <summary>
/// A member's offer or request for one catalog skill, with a short title, a
/// description and how long one session takes. Every change bumps
/// <see cref="Version"/>; callers send the version they read, so two tabs
/// cannot silently overwrite each other.
/// </summary>
public sealed class Post
{
    public const int TitleMinLength = 5;
    public const int TitleMaxLength = 100;
    public const int BodyMaxLength = 2000;
    public const int SessionMinutesMin = 15;
    public const int SessionMinutesMax = 180;
    public const int SessionMinutesStep = 15;

    private Post()
    {
    }

    public Guid Id { get; private set; }

    public Guid AuthorId { get; private set; }

    public PostKind Kind { get; private set; }

    public Guid SkillId { get; private set; }

    public string Title { get; private set; } = string.Empty;

    public string Body { get; private set; } = string.Empty;

    /// <summary>Length of one session in minutes, a multiple of 15 between 15 and 180.</summary>
    public int SessionMinutes { get; private set; }

    public PostStatus Status { get; private set; }

    public int Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public DateTimeOffset? PublishedAt { get; private set; }

    public DateTimeOffset? ArchivedAt { get; private set; }

    public static Post Draft(Guid id, Guid authorId, PostContent content, DateTimeOffset now)
    {
        if (id == Guid.Empty)
        {
            throw new DomainException("post.id_required", "A post id is required.");
        }

        if (authorId == Guid.Empty)
        {
            throw new DomainException("post.author_required", "A post needs an author.");
        }

        var post = new Post
        {
            Id = id,
            AuthorId = authorId,
            Status = PostStatus.Draft,
            Version = 1,
            CreatedAt = now.ToUniversalTime(),
        };
        post.Apply(content, now);
        return post;
    }

    /// <summary>Replaces the content. Drafts and published posts can be edited; archived ones cannot.</summary>
    public void Edit(int expectedVersion, PostContent content, DateTimeOffset now)
    {
        CheckVersion(expectedVersion);
        if (Status is PostStatus.Archived or PostStatus.Hidden)
        {
            throw new DomainException("post.not_editable", $"{(Status == PostStatus.Hidden ? "Posts hidden by a moderator" : "Archived posts")} cannot be edited.");
        }

        Apply(content, now);
        Version++;
    }

    public void Publish(int expectedVersion, DateTimeOffset now)
    {
        CheckVersion(expectedVersion);
        if (Status != PostStatus.Draft)
        {
            throw new DomainException("post.invalid_transition", $"Only drafts can be published; this post is {Status.ToName()}.");
        }

        Status = PostStatus.Published;
        PublishedAt = now.ToUniversalTime();
        UpdatedAt = now.ToUniversalTime();
        Version++;
    }

    public void Archive(int expectedVersion, DateTimeOffset now)
    {
        CheckVersion(expectedVersion);
        if (Status == PostStatus.Archived)
        {
            throw new DomainException("post.invalid_transition", "This post is already archived.");
        }

        Status = PostStatus.Archived;
        ArchivedAt = now.ToUniversalTime();
        UpdatedAt = now.ToUniversalTime();
        Version++;
    }

    /// <summary>
    /// A moderator's "content hidden" decision: a published post leaves the
    /// board, matches and invitations. Returns false (nothing changes) when the
    /// post is no longer published, for example because its author archived it.
    /// </summary>
    public bool HideByModerator(DateTimeOffset now)
    {
        if (Status != PostStatus.Published)
        {
            return false;
        }

        Status = PostStatus.Hidden;
        UpdatedAt = now.ToUniversalTime();
        Version++;
        return true;
    }

    /// <summary>An overturned appeal publishes a hidden post again; returns false when it is not hidden.</summary>
    public bool RestoreByModerator(DateTimeOffset now)
    {
        if (Status != PostStatus.Hidden)
        {
            return false;
        }

        Status = PostStatus.Published;
        UpdatedAt = now.ToUniversalTime();
        Version++;
        return true;
    }

    private void CheckVersion(int expectedVersion)
    {
        if (expectedVersion != Version)
        {
            throw new DomainException("post.stale_version", "This post changed since you loaded it. Reload and try again.");
        }
    }

    private void Apply(PostContent content, DateTimeOffset now)
    {
        if (!Enum.IsDefined(content.Kind))
        {
            throw new DomainException("post.kind_invalid", "Choose offer or request.");
        }

        if (content.SkillId == Guid.Empty)
        {
            throw new DomainException("post.skill_required", "Choose a skill from the catalog.");
        }

        var title = content.Title?.Trim() ?? string.Empty;
        if (title.Length is < TitleMinLength or > TitleMaxLength)
        {
            throw new DomainException("post.title_length", $"Titles must be {TitleMinLength}-{TitleMaxLength} characters.");
        }

        if (title.Any(char.IsControl))
        {
            throw new DomainException("post.title_invalid", "Titles are a single line without control characters.");
        }

        var body = content.Body?.Trim() ?? string.Empty;
        if (body.Length > BodyMaxLength)
        {
            throw new DomainException("post.body_length", $"Descriptions can be up to {BodyMaxLength} characters.");
        }

        if (body.Any(character => char.IsControl(character) && character is not '\n' and not '\r'))
        {
            throw new DomainException("post.body_invalid", "Descriptions cannot contain control characters.");
        }

        if (content.SessionMinutes is < SessionMinutesMin or > SessionMinutesMax
            || content.SessionMinutes % SessionMinutesStep != 0)
        {
            throw new DomainException(
                "post.session_minutes_invalid",
                $"Sessions last {SessionMinutesMin}-{SessionMinutesMax} minutes in steps of {SessionMinutesStep}.");
        }

        Kind = content.Kind;
        SkillId = content.SkillId;
        Title = title;
        Body = body.ReplaceLineEndings("\n");
        SessionMinutes = content.SessionMinutes;
        UpdatedAt = now.ToUniversalTime();
    }
}

/// <summary>The editable part of a post.</summary>
public sealed record PostContent(PostKind Kind, Guid SkillId, string Title, string? Body, int SessionMinutes);
