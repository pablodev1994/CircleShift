namespace CircleShift.Domain.Posts;

/// <summary>
/// Post lifecycle: <see cref="Draft"/> → <see cref="Published"/> →
/// <see cref="Archived"/>, and a draft can be archived without ever being
/// published. Archived is final; members post again instead of reviving it.
/// </summary>
public enum PostStatus
{
    Draft,
    Published,
    Archived,
}

/// <summary>The lower-case names used in the API and the database.</summary>
public static class PostStatuses
{
    public static string ToName(this PostStatus status) => status switch
    {
        PostStatus.Draft => "draft",
        PostStatus.Published => "published",
        PostStatus.Archived => "archived",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown post status."),
    };

    public static bool TryParse(string? name, out PostStatus status)
    {
        switch (name?.Trim().ToLowerInvariant())
        {
            case "draft":
                status = PostStatus.Draft;
                return true;
            case "published":
                status = PostStatus.Published;
                return true;
            case "archived":
                status = PostStatus.Archived;
                return true;
            default:
                status = default;
                return false;
        }
    }
}
