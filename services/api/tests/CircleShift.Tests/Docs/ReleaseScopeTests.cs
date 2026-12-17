using System.Text.RegularExpressions;
using System.Xml.Linq;
using CircleShift.Tests.Api;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace CircleShift.Tests.Docs;

/// <summary>
/// Keeps <c>docs/release/v1-scope.md</c> equal to the release candidate: one
/// version everywhere, the frozen HTTP routes equal to the registered ones,
/// the newest migration named, every acceptance row backed by files that
/// exist, and a changelog section for the version. Set
/// <c>RELEASE_SCOPE_WRITE=1</c> to rewrite the routes and migration from the code.
/// </summary>
public sealed partial class ReleaseScopeTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string ScopeDoc = "docs/release/v1-scope.md";

    private static readonly string[] Statuses = ["met", "partial", "v1.1"];

    [Fact]
    public void One_version_everywhere()
    {
        var version = File.ReadAllText(RepoFile("VERSION")).Trim();
        Assert.Matches(@"^\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?$", version);

        var csproj = XDocument.Load(RepoFile("services/api/src/CircleShift.Api/CircleShift.Api.csproj"));
        Assert.Equal(version, csproj.Descendants("Version").Single().Value);
        Assert.Equal(version, PackageVersion("package.json"));
        Assert.Equal(version, PackageVersion("apps/web/package.json"));
        Assert.Contains($"**Version:** `{version}`", File.ReadAllText(RepoFile(ScopeDoc)), StringComparison.Ordinal);
    }

    [Fact]
    public void Frozen_routes_equal_the_registered_routes()
    {
        var registered = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(endpoint => !endpoint.RoutePattern.RawText!.TrimStart('/').StartsWith("openapi", StringComparison.Ordinal))
            .SelectMany(endpoint => (endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? [])
                .Select(method => $"{method} | /{endpoint.RoutePattern.RawText!.TrimStart('/')}"))
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.True(registered.Count > 60, $"route inventory looks incomplete: {registered.Count}");

        if (Environment.GetEnvironmentVariable("RELEASE_SCOPE_WRITE") == "1")
        {
            Replace("api", ["| Method | Path |", "|---|---|", .. registered.Select(route => $"| {route.Replace(" | ", " | `", StringComparison.Ordinal)}` |")]);
        }

        var documented = DocTables.Rows(ScopeDoc, "api").Select(row => row.Replace("`", string.Empty, StringComparison.Ordinal)).ToList();
        Assert.Equal(registered, documented);
    }

    [Fact]
    public void Newest_migration_is_named()
    {
        var newest = Directory.GetFiles(RepoFile("services/api/src/CircleShift.Infrastructure/Persistence/Migrations"), "2*.cs")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(name => !name!.EndsWith(".Designer", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Last()!;

        if (Environment.GetEnvironmentVariable("RELEASE_SCOPE_WRITE") == "1")
        {
            Replace("migration", [$"Newest migration: `{newest}`"]);
        }

        Assert.Contains($"Newest migration: `{newest}`", File.ReadAllText(RepoFile(ScopeDoc)), StringComparison.Ordinal);
    }

    [Fact]
    public void Every_acceptance_row_has_a_status_and_existing_evidence()
    {
        var rows = DocTables.Rows(ScopeDoc, "acceptance");
        Assert.True(rows.Count >= 12, $"expected at least 12 acceptance rows, found {rows.Count}");

        var ids = new List<string>();
        foreach (var row in rows)
        {
            var cells = row.Split(" | ");
            Assert.Equal(5, cells.Length);
            ids.Add(cells[0]);
            Assert.Contains(cells[3], Statuses);

            var evidence = EvidencePath().Matches(cells[4]).Select(match => match.Groups[1].Value).ToList();
            Assert.True(evidence.Count > 0, $"{cells[0]} cites no evidence files");
            foreach (var path in evidence)
            {
                Assert.True(File.Exists(RepoFile(path)) || Directory.Exists(RepoFile(path)), $"{cells[0]} cites missing {path}");
            }

            if (cells[3] != "met")
            {
                Assert.True(cells[2].Length > 0, $"{cells[0]} is {cells[3]} but says nothing about the gap");
            }
        }

        Assert.Equal(ids.Distinct().Count(), ids.Count);
        Assert.Equal(Enumerable.Range(1, ids.Count).Select(number => $"A{number}"), ids);
    }

    [Fact]
    public void Changelog_has_a_section_for_the_version()
    {
        var version = File.ReadAllText(RepoFile("VERSION")).Trim();
        var changelog = File.ReadAllText(RepoFile("CHANGELOG.md"));
        Assert.True(
            changelog.Contains($"## {version}", StringComparison.Ordinal) || changelog.Contains("## Unreleased", StringComparison.Ordinal),
            "CHANGELOG.md has neither a section for the version nor an Unreleased section");
    }

    private static string PackageVersion(string path)
    {
        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(RepoFile(path)));
        return json.RootElement.GetProperty("version").GetString()!;
    }

    private static void Replace(string name, IReadOnlyList<string> lines)
    {
        var path = RepoFile(ScopeDoc);
        var text = File.ReadAllText(path);
        var start = text.IndexOf($"<!-- {name}:start -->", StringComparison.Ordinal);
        var end = text.IndexOf($"<!-- {name}:end -->", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, $"{ScopeDoc} has no {name} markers.");
        var head = text[..(start + $"<!-- {name}:start -->".Length)];
        File.WriteAllText(path, $"{head}\n{string.Join('\n', lines)}\n{text[end..]}");
    }

    private static string RepoFile(string relative)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "VERSION")))
            {
                return Path.Combine(directory.FullName, relative);
            }
        }

        throw new FileNotFoundException($"VERSION not found above {AppContext.BaseDirectory}.");
    }

    [GeneratedRegex(@"`([^`]+)`")]
    private static partial Regex EvidencePath();
}
