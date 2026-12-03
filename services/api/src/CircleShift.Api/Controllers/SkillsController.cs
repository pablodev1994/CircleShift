using CircleShift.Api.Errors;
using CircleShift.Domain.Skills;
using CircleShift.Infrastructure.Skills;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CircleShift.Api.Controllers;

/// <summary>The canonical skill catalog. Read-only and open to visitors; admins manage it later.</summary>
[ApiController]
[Route("api/v1/skills")]
[Produces("application/json")]
public sealed class SkillsController(SkillCatalogService catalog) : ControllerBase
{
    [HttpGet]
    [AllowAnonymous]
    [ProducesResponseType<IReadOnlyList<SkillResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<IReadOnlyList<SkillResponse>>> List([FromQuery] string? category, CancellationToken cancellationToken)
    {
        SkillCategory? wanted = null;
        if (!string.IsNullOrWhiteSpace(category))
        {
            if (!SkillCatalogService.TryParseCategory(category, out var parsed))
            {
                return UnprocessableEntity(ApiErrors.For(HttpContext, "skills.category_invalid", "Unknown skill category."));
            }

            wanted = parsed;
        }

        var skills = await catalog.ListAsync(wanted, cancellationToken);
        return Ok(skills.Select(skill => new SkillResponse(skill.Id, skill.Slug, skill.Name, SkillCategories.ToName(skill.Category))).ToList());
    }
}

public sealed record SkillResponse(Guid Id, string Slug, string Name, string Category);

/// <summary>Lower-case category names for the API.</summary>
public static class SkillCategories
{
    public static string ToName(SkillCategory category) => category.ToString().ToLowerInvariant();
}
