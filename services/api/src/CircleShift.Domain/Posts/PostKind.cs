namespace CircleShift.Domain.Posts;

/// <summary>
/// Which way a post points at its skill: the author can teach it
/// (<see cref="Offer"/>) or wants to learn it (<see cref="Request"/>).
/// Matching pairs one member's offers with another member's requests.
/// </summary>
public enum PostKind
{
    Offer,
    Request,
}

/// <summary>The lower-case names used in the API and the database.</summary>
public static class PostKinds
{
    public static string ToName(this PostKind kind) => kind switch
    {
        PostKind.Offer => "offer",
        PostKind.Request => "request",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown post kind."),
    };

    public static bool TryParse(string? name, out PostKind kind)
    {
        switch (name?.Trim().ToLowerInvariant())
        {
            case "offer":
                kind = PostKind.Offer;
                return true;
            case "request":
                kind = PostKind.Request;
                return true;
            default:
                kind = default;
                return false;
        }
    }
}
