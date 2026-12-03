using CircleShift.Domain.Skills;
using CircleShift.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CircleShift.Infrastructure.Skills;

/// <summary>Read access to the canonical skill catalog that posts point at.</summary>
public sealed class SkillCatalogService(CircleShiftDbContext db)
{
    /// <summary>The whole catalog (or one category), grouped by category and then by name.</summary>
    public async Task<IReadOnlyList<Skill>> ListAsync(SkillCategory? category, CancellationToken cancellationToken = default)
    {
        var skills = db.Skills.AsNoTracking();
        if (category is { } wanted)
        {
            skills = skills.Where(skill => skill.Category == wanted);
        }

        // Category is stored as text, so order in memory by the enum's declared order.
        var list = await skills.ToListAsync(cancellationToken);
        return [.. list.OrderBy(skill => skill.Category).ThenBy(skill => skill.Name, StringComparer.Ordinal)];
    }

    public static bool TryParseCategory(string? name, out SkillCategory category) =>
        Enum.TryParse(name?.Trim(), ignoreCase: true, out category)
        && Enum.IsDefined(category)
        && !int.TryParse(name, out _);
}
