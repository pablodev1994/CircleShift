using CircleShift.Application.Abstractions;
using CircleShift.Domain;
using CircleShift.Domain.Availability;
using CircleShift.Domain.Matching;
using CircleShift.Domain.Members;
using CircleShift.Domain.Posts;
using CircleShift.Infrastructure.Persistence;
using CircleShift.Infrastructure.Posts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CircleShift.Infrastructure.Matching;

/// <summary>
/// Ranked matches for one of the caller's own published posts (ADR 0003).
/// Hard filters decide who may appear at all and run before any scoring:
/// candidates are other members' published posts of the opposite kind in the
/// same skill category, whose author's profile is not hidden, with no block
/// in either direction (all in the database query), and — when both members
/// list languages — at least one shared language. Only then is each candidate
/// scored with the keyword baseline, reciprocal skills and shared weekly
/// availability. Scores never add or remove candidates.
/// Text similarity uses stored embeddings of the configured model when both
/// posts have a vector of their current text (the request never calls the
/// model), and the keyword baseline otherwise — so a model outage or a stale
/// vector only changes how text is compared, never who is eligible.
/// </summary>
public sealed class MatchService(CircleShiftDbContext db, IClock clock, IEmbeddingProvider embeddings, ILogger<MatchService> logger)
{
    public const int DefaultLimit = 10;
    public const int MaxLimit = 20;

    /// <summary>Upper bound on posts loaded for scoring, so ranking cost stays flat as the board grows.</summary>
    public const int MaxCandidates = 200;

    public const string Disclaimer = "Suggested match, availability not yet confirmed";

    public async Task<MatchResults> ForPostAsync(Guid memberId, Guid postId, int? limit, CancellationToken cancellationToken = default)
    {
        var take = limit ?? DefaultLimit;
        if (take is < 1 or > MaxLimit)
        {
            throw new DomainException("matches.limit_invalid", $"Ask for 1-{MaxLimit} matches.");
        }

        var own = await db.Posts.AsNoTracking()
            .SingleOrDefaultAsync(post => post.Id == postId && post.AuthorId == memberId, cancellationToken)
            ?? throw new DomainException("matches.post_not_found", "No post of yours with this id.");
        if (own.Status != PostStatus.Published)
        {
            throw new DomainException(
                "matches.post_not_published",
                "Matches are found for published posts. Publish this post first.");
        }

        var me = await db.Members.AsNoTracking().SingleAsync(member => member.Id == memberId, cancellationToken);
        var ownSkill = await db.Skills.AsNoTracking().SingleAsync(skill => skill.Id == own.SkillId, cancellationToken);
        var wantedKind = own.Kind == PostKind.Offer ? PostKind.Request : PostKind.Offer;
        var categorySkills = db.Skills.Where(skill => skill.Category == ownSkill.Category).Select(skill => skill.Id);

        var candidates = await db.Posts.AsNoTracking()
            .Where(post =>
                post.Status == PostStatus.Published
                && post.Kind == wantedKind
                && post.AuthorId != memberId
                && categorySkills.Contains(post.SkillId)
                && db.Members.Any(author => author.Id == post.AuthorId && author.Visibility != ProfileVisibility.Hidden)
                && !db.MemberBlocks.Any(block =>
                    (block.BlockerId == memberId && block.BlockedId == post.AuthorId)
                    || (block.BlockerId == post.AuthorId && block.BlockedId == memberId)))
            .OrderBy(post => post.SkillId == own.SkillId ? 0 : 1)
            .ThenByDescending(post => post.PublishedAt)
            .ThenBy(post => post.Id)
            .Take(MaxCandidates)
            .ToListAsync(cancellationToken);

        var authorIds = candidates.Select(post => post.AuthorId).Distinct().ToList();
        var authors = await db.Members.AsNoTracking()
            .Where(member => authorIds.Contains(member.Id))
            .Select(member => new { member.Id, member.DisplayName, member.Languages })
            .ToDictionaryAsync(member => member.Id, cancellationToken);

        // Language is a hard filter only when both members said which they speak.
        var eligible = candidates
            .Where(post => me.Languages.Count == 0
                || authors[post.AuthorId].Languages.Count == 0
                || authors[post.AuthorId].Languages.Intersect(me.Languages, StringComparer.Ordinal).Any())
            .ToList();

        var reciprocal = await ReciprocalSkillsAsync(memberId, own.Kind, wantedKind, authorIds, cancellationToken);
        var sharedMinutes = await SharedAvailabilityAsync(memberId, authorIds, cancellationToken);

        var skillIds = eligible.Select(post => post.SkillId).Append(own.SkillId).Distinct().ToList();
        var skills = await db.Skills.AsNoTracking()
            .Where(skill => skillIds.Contains(skill.Id))
            .ToDictionaryAsync(skill => skill.Id, cancellationToken);

        var vectors = await CurrentVectorsAsync([.. eligible, own], cancellationToken);
        var ownVector = vectors.GetValueOrDefault(own.Id);
        var ownKeywords = KeywordBaseline.Keywords($"{own.Title}\n{own.Body}");
        var ranked = eligible
            .Select(post =>
            {
                var author = authors[post.AuthorId];
                var skill = skills[post.SkillId];
                var (similarity, shared) = KeywordBaseline.Compare(ownKeywords, KeywordBaseline.Keywords($"{post.Title}\n{post.Body}"));
                double? semantic = ownVector is not null && vectors.TryGetValue(post.Id, out var vector) && vector.Length == ownVector.Length
                    ? EmbeddingText.Similarity(ownVector, vector)
                    : null;
                var signals = new MatchSignals(
                    post.SkillId == own.SkillId ? SkillRelation.Same : SkillRelation.SameCategory,
                    similarity,
                    shared,
                    reciprocal.TryGetValue(post.AuthorId, out var names) ? names : [],
                    sharedMinutes.GetValueOrDefault(post.AuthorId),
                    own.SessionMinutes,
                    [.. me.Languages.Intersect(author.Languages, StringComparer.Ordinal).Order(StringComparer.Ordinal)],
                    semantic);
                var components = MatchScore.Components(signals);
                return new MatchView(
                    ToView(post, author.DisplayName, skill),
                    MatchScore.Combine(components),
                    components,
                    MatchScore.Reasons(signals, skill.Name),
                    semantic is null ? SimilaritySources.Keyword : SimilaritySources.Embedding);
            })
            .OrderByDescending(match => match.Score)
            .ThenByDescending(match => match.Post.PublishedAt)
            .ThenBy(match => match.Post.Id)
            .Take(take)
            .ToList();

        var semanticCount = ranked.Count(match => match.SimilaritySource == SimilaritySources.Embedding);
        logger.LogInformation(
            "Ranked {Count} of {Eligible} eligible candidates for post {PostId} of member {MemberId} ({Semantic} by embedding similarity)",
            ranked.Count,
            eligible.Count,
            own.Id,
            memberId,
            semanticCount);

        return new MatchResults(
            ToView(own, me.DisplayName, ownSkill),
            semanticCount > 0 ? $"{MatchScore.SemanticModelVersion}+{embeddings.ModelVersion}" : KeywordBaseline.ModelVersion,
            embeddings.ModelVersion,
            eligible.Count,
            ranked);
    }

    /// <summary>
    /// Stored vectors of the configured model whose text hash still matches
    /// the post; a vector made from older text is ignored until the worker
    /// refreshes it.
    /// </summary>
    private async Task<Dictionary<Guid, float[]>> CurrentVectorsAsync(IReadOnlyList<Post> posts, CancellationToken cancellationToken)
    {
        var ids = posts.Select(post => post.Id).ToList();
        var model = embeddings.ModelVersion;
        var stored = await db.PostEmbeddings.AsNoTracking()
            .Where(embedding => embedding.ModelVersion == model && ids.Contains(embedding.PostId))
            .ToDictionaryAsync(embedding => embedding.PostId, cancellationToken);

        var current = new Dictionary<Guid, float[]>();
        foreach (var post in posts)
        {
            if (stored.TryGetValue(post.Id, out var embedding)
                && embedding.ContentHash == EmbeddingText.HashForPost(post.Title, post.Body))
            {
                current[post.Id] = embedding.Vector;
            }
        }

        return current;
    }

    /// <summary>
    /// Per candidate author, the skills they ask for (or offer) on their own
    /// published posts that the caller offers (or asks for) on theirs — what
    /// the caller could give back in return.
    /// </summary>
    private async Task<Dictionary<Guid, IReadOnlyList<string>>> ReciprocalSkillsAsync(
        Guid memberId,
        PostKind ownKind,
        PostKind wantedKind,
        List<Guid> authorIds,
        CancellationToken cancellationToken)
    {
        if (authorIds.Count == 0)
        {
            return [];
        }

        var mySkills = db.Posts
            .Where(post => post.AuthorId == memberId && post.Status == PostStatus.Published && post.Kind == wantedKind)
            .Select(post => post.SkillId);
        var pairs = await db.Posts.AsNoTracking()
            .Where(post =>
                authorIds.Contains(post.AuthorId)
                && post.Status == PostStatus.Published
                && post.Kind == ownKind
                && mySkills.Contains(post.SkillId))
            .Join(db.Skills, post => post.SkillId, skill => skill.Id, (post, skill) => new { post.AuthorId, skill.Name })
            .Distinct()
            .ToListAsync(cancellationToken);

        return pairs
            .GroupBy(pair => pair.AuthorId)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<string>)[.. group.Select(pair => pair.Name).Distinct().Order(StringComparer.Ordinal)]);
    }

    /// <summary>Minutes in the coming <see cref="MatchScore.AvailabilityHorizon"/> when both weekly availabilities overlap.</summary>
    private async Task<Dictionary<Guid, int>> SharedAvailabilityAsync(Guid memberId, List<Guid> authorIds, CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, int>();
        if (authorIds.Count == 0)
        {
            return result;
        }

        var memberIds = authorIds.Append(memberId).ToList();
        var windows = (await db.AvailabilityWindows.AsNoTracking()
                .Where(window => memberIds.Contains(window.MemberId))
                .ToListAsync(cancellationToken))
            .ToLookup(window => window.MemberId);
        if (!windows.Contains(memberId))
        {
            return result;
        }

        var from = clock.UtcNow;
        var to = from + MatchScore.AvailabilityHorizon;
        var mine = AvailabilityCalendar.Expand(windows[memberId], from, to);
        foreach (var authorId in authorIds.Where(windows.Contains))
        {
            var shared = AvailabilityCalendar.Intersect(mine, AvailabilityCalendar.Expand(windows[authorId], from, to));
            result[authorId] = (int)shared.Sum(interval => (interval.End - interval.Start).TotalMinutes);
        }

        return result;
    }

    private static PostView ToView(Post post, string authorName, Domain.Skills.Skill skill) => new(
        post.Id,
        post.Kind,
        post.Status,
        post.Title,
        post.Body,
        post.SessionMinutes,
        post.Version,
        new PostAuthor(post.AuthorId, authorName),
        new PostSkill(skill.Id, skill.Slug, skill.Name, skill.Category),
        post.CreatedAt,
        post.UpdatedAt,
        post.PublishedAt,
        post.ArchivedAt);
}

/// <summary>One ranked candidate; <see cref="SimilaritySource"/> says how its text was compared (<see cref="SimilaritySources"/>).</summary>
public sealed record MatchView(
    PostView Post,
    double Score,
    MatchComponents Components,
    IReadOnlyList<MatchReason> Reasons,
    string SimilaritySource);

/// <summary>
/// The ranked matches for <see cref="Post"/>; <see cref="Eligible"/> counts
/// candidates that passed every hard filter. <see cref="ModelVersion"/> is the
/// ranking actually used, <see cref="EmbeddingModel"/> the configured vector space.
/// </summary>
public sealed record MatchResults(PostView Post, string ModelVersion, string EmbeddingModel, int Eligible, IReadOnlyList<MatchView> Items);

public static class SimilaritySources
{
    public const string Embedding = "embedding";
    public const string Keyword = "keyword";
}
