using System.ComponentModel.DataAnnotations;
using CircleShift.Api.Authorization;
using CircleShift.Api.Errors;
using CircleShift.Domain.Posts;
using CircleShift.Domain.Skills;
using CircleShift.Infrastructure.Posts;
using CircleShift.Infrastructure.Skills;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CircleShift.Api.Controllers;

/// <summary>
/// Offers and requests. The board and single posts are readable by visitors
/// under the author's profile visibility; writes need <c>posts.write</c> and
/// only ever touch the caller's own posts. Every change sends the
/// <c>version</c> it was based on and gets 409 <c>post.stale_version</c> if
/// the post moved on.
/// </summary>
[ApiController]
[Route("api/v1/posts")]
[Produces("application/json")]
public sealed class PostsController(PostService posts) : ControllerBase
{
    /// <summary>Published posts, newest first. Pass <c>nextCursor</c> back as <c>cursor</c> for the next page.</summary>
    [HttpGet]
    [AllowAnonymous]
    [ProducesResponseType<FeedResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<FeedResponse>> Search(
        [FromQuery] string? kind,
        [FromQuery] string? skill,
        [FromQuery] string? category,
        [FromQuery(Name = "q")] string? text,
        [FromQuery] string? cursor,
        [FromQuery] int? limit,
        CancellationToken cancellationToken)
    {
        PostKind? wantedKind = null;
        if (!string.IsNullOrWhiteSpace(kind))
        {
            if (!PostKinds.TryParse(kind, out var parsedKind))
            {
                return Invalid("posts.kind_invalid", "Filter by offer or request.");
            }

            wantedKind = parsedKind;
        }

        SkillCategory? wantedCategory = null;
        if (!string.IsNullOrWhiteSpace(category))
        {
            if (!SkillCatalogService.TryParseCategory(category, out var parsedCategory))
            {
                return Invalid("posts.category_invalid", "Unknown skill category.");
            }

            wantedCategory = parsedCategory;
        }

        if (!string.IsNullOrWhiteSpace(skill) && !Skill.IsValidSlug(skill.Trim()))
        {
            return Invalid("posts.skill_invalid", "Skill filters use a catalog slug such as bike-repair.");
        }

        var page = await posts.SearchAsync(
            User.MemberId(),
            new FeedQuery(wantedKind, skill, wantedCategory, text, string.IsNullOrEmpty(cursor) ? null : cursor, limit),
            cancellationToken);
        return Ok(new FeedResponse([.. page.Items.Select(PostResponse.From)], page.Limit, page.NextCursor));
    }

    /// <summary>The caller's own posts in every status, most recently changed first.</summary>
    [HttpGet("mine")]
    [ProducesResponseType<OwnPostsResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<OwnPostsResponse>> ListOwn(
        [FromQuery] string? status,
        [FromQuery] int? limit,
        [FromQuery] int? offset,
        CancellationToken cancellationToken)
    {
        PostStatus? wanted = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!PostStatuses.TryParse(status, out var parsed))
            {
                return Invalid("posts.status_invalid", "Filter by draft, published, archived or hidden.");
            }

            wanted = parsed;
        }

        var page = await posts.ListOwnAsync(User.RequireMemberId(), wanted, limit, offset, cancellationToken);
        return Ok(new OwnPostsResponse([.. page.Items.Select(PostResponse.From)], page.Total, page.Limit, page.Offset));
    }

    [HttpGet("{postId:guid}")]
    [AllowAnonymous]
    [ProducesResponseType<PostResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PostResponse>> Get(Guid postId, CancellationToken cancellationToken) =>
        await posts.FindAsync(User.MemberId(), postId, cancellationToken) is { } post
            ? Ok(PostResponse.From(post))
            : NotFound(ApiErrors.For(HttpContext, "post.not_found", "No post with this id."));

    /// <summary>Creates a draft, or publishes straight away with <c>publish: true</c>.</summary>
    [HttpPost]
    [Authorize(Policy = Permissions.PostsWrite)]
    [ProducesResponseType<PostResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ApiError>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ApiError>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<PostResponse>> Create(CreatePostRequest request, CancellationToken cancellationToken)
    {
        if (!PostKinds.TryParse(request.Kind, out var kind))
        {
            return Invalid("post.kind_invalid", "Choose offer or request.");
        }

        var post = await posts.CreateAsync(
            User.RequireMemberId(),
            new PostDraft(kind, request.Skill, request.Title, request.Body, request.SessionMinutes),
            request.Publish,
            cancellationToken);
        return CreatedAtAction(nameof(Get), new { postId = post.Id }, PostResponse.From(post));
    }

    [HttpPut("{postId:guid}")]
    [Authorize(Policy = Permissions.PostsWrite)]
    [ProducesResponseType<PostResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiError>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ApiError>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<PostResponse>> Edit(Guid postId, EditPostRequest request, CancellationToken cancellationToken)
    {
        if (!PostKinds.TryParse(request.Kind, out var kind))
        {
            return Invalid("post.kind_invalid", "Choose offer or request.");
        }

        var post = await posts.EditAsync(
            User.RequireMemberId(),
            postId,
            request.Version,
            new PostDraft(kind, request.Skill, request.Title, request.Body, request.SessionMinutes),
            cancellationToken);
        return Ok(PostResponse.From(post));
    }

    [HttpPost("{postId:guid}/publish")]
    [Authorize(Policy = Permissions.PostsWrite)]
    [ProducesResponseType<PostResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiError>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<PostResponse>> Publish(Guid postId, PostVersionRequest request, CancellationToken cancellationToken) =>
        Ok(PostResponse.From(await posts.PublishAsync(User.RequireMemberId(), postId, request.Version, cancellationToken)));

    [HttpPost("{postId:guid}/archive")]
    [Authorize(Policy = Permissions.PostsWrite)]
    [ProducesResponseType<PostResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiError>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<PostResponse>> Archive(Guid postId, PostVersionRequest request, CancellationToken cancellationToken) =>
        Ok(PostResponse.From(await posts.ArchiveAsync(User.RequireMemberId(), postId, request.Version, cancellationToken)));

    private UnprocessableEntityObjectResult Invalid(string code, string message) =>
        UnprocessableEntity(ApiErrors.For(HttpContext, code, message));
}

public sealed record CreatePostRequest(
    [Required] string Kind,
    [Required] string Skill,
    [Required] string Title,
    string? Body,
    int SessionMinutes,
    bool Publish = false);

public sealed record EditPostRequest(
    [Required] string Kind,
    [Required] string Skill,
    [Required] string Title,
    string? Body,
    int SessionMinutes,
    [Range(1, int.MaxValue)] int Version);

public sealed record PostVersionRequest([Range(1, int.MaxValue)] int Version);

public sealed record PostAuthorResponse(Guid Id, string DisplayName);

public sealed record PostResponse(
    Guid Id,
    string Kind,
    string Status,
    string Title,
    string Body,
    int SessionMinutes,
    int Version,
    PostAuthorResponse Author,
    SkillResponse Skill,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? PublishedAt,
    DateTimeOffset? ArchivedAt)
{
    public static PostResponse From(PostView post) => new(
        post.Id,
        post.Kind.ToName(),
        post.Status.ToName(),
        post.Title,
        post.Body,
        post.SessionMinutes,
        post.Version,
        new PostAuthorResponse(post.Author.Id, post.Author.DisplayName),
        new SkillResponse(post.Skill.Id, post.Skill.Slug, post.Skill.Name, SkillCategories.ToName(post.Skill.Category)),
        post.CreatedAt,
        post.UpdatedAt,
        post.PublishedAt,
        post.ArchivedAt);
}

public sealed record FeedResponse(IReadOnlyList<PostResponse> Items, int Limit, string? NextCursor);

public sealed record OwnPostsResponse(IReadOnlyList<PostResponse> Items, int Total, int Limit, int Offset);
