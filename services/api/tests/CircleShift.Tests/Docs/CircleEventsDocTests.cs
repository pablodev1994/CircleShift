using System.Text.RegularExpressions;
using CircleShift.Domain.Circles;
using CircleShift.Domain.Metrics;

namespace CircleShift.Tests.Docs;

/// <summary>
/// Keeps docs/circles/events-and-metrics.md equal to the circle rules, the
/// weekly metrics the API reports and the definitions the web dashboard shows.
/// </summary>
public sealed partial class CircleEventsDocTests
{
    private const string Doc = "docs/circles/events-and-metrics.md";
    private const string DashboardRules = "apps/web/src/app/core/metrics/metric-rules.ts";

    [Fact]
    public void Event_limit_table_matches_the_domain_constants()
    {
        var expected = new Dictionary<string, string>
        {
            ["CapacityMin"] = CircleEvent.CapacityMin.ToString(),
            ["CapacityMax"] = CircleEvent.CapacityMax.ToString(),
            ["MinutesMin"] = CircleEvent.MinutesMin.ToString(),
            ["MinutesMax"] = CircleEvent.MinutesMax.ToString(),
            ["MinuteStep"] = CircleEvent.MinuteStep.ToString(),
            ["MinimumNotice"] = CircleEvent.MinimumNotice.TotalHours.ToString("0"),
            ["MaximumLead"] = CircleEvent.MaximumLead.TotalDays.ToString("0"),
            ["MaxCirclesPerOrganizer"] = Circle.MaxCirclesPerOrganizer.ToString(),
        };

        var documented = DocTables.Rows(Doc, "event-limits")
            .Select(row => row.Split(" | "))
            .ToDictionary(cells => ConstantName().Match(cells[0]).Groups[1].Value, cells => cells[1]);

        Assert.Equal(expected.OrderBy(pair => pair.Key), documented.OrderBy(pair => pair.Key));
    }

    [Fact]
    public void Week_metric_table_lists_every_reported_figure()
    {
        var reported = typeof(WeekFigures).GetProperties()
            .Select(property => property.Name)
            .Where(name => name is not (nameof(WeekFigures.WeekStart) or nameof(WeekFigures.Complete)))
            .Select(name => char.ToLowerInvariant(name[0]) + name[1..])
            .Order();

        var documented = DocTables.Rows(Doc, "week-metrics").Select(row => row.Split(" | ")[0].Trim('`')).Order();

        Assert.Equal(reported, documented);
    }

    [Fact]
    public void Week_metric_table_uses_the_dashboard_labels_and_definitions()
    {
        var source = File.ReadAllText(Find(DashboardRules));
        var dashboard = DashboardMetric().Matches(source)
            .Select(match => $"`{match.Groups["key"].Value}` | {match.Groups["label"].Value} | {match.Groups["definition"].Value}")
            .ToList();

        Assert.NotEmpty(dashboard);
        Assert.Equal(dashboard, DocTables.Rows(Doc, "week-metrics"));
    }

    private static string Find(string path)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, path);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException($"{path} not found above {AppContext.BaseDirectory}.");
    }

    [GeneratedRegex(@"\(`(\w+)`")]
    private static partial Regex ConstantName();

    [GeneratedRegex(@"\{ key: '(?<key>\w+)', label: '(?<label>[^']+)', definition: '(?<definition>[^']+)' \}")]
    private static partial Regex DashboardMetric();
}
