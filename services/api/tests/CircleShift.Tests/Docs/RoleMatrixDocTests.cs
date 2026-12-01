using System.Reflection;
using System.Text.RegularExpressions;
using CircleShift.Api.Authorization;
using CircleShift.Api.Controllers;
using CircleShift.Domain.Members;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;

namespace CircleShift.Tests.Docs;

/// <summary>
/// Keeps <c>docs/security/role-matrix.md</c> honest: the permission table must
/// match <see cref="Permissions"/>, and the endpoint table must match the
/// controllers' routes and authorization attributes.
/// </summary>
public sealed partial class RoleMatrixDocTests
{
    private const string DocPath = "docs/security/role-matrix.md";

    private static readonly CommunityRole[] RoleColumns = [CommunityRole.Coordinator, CommunityRole.Moderator, CommunityRole.Admin];

    [Fact]
    public void Permission_table_matches_the_code()
    {
        var expected = Permissions.All
            .Select(permission =>
            {
                var cells = new List<string> { $"`{permission}`", Mark(Permissions.Baseline.Contains(permission)) };
                // Role holders are members too, so each column shows what that role ends up with.
                cells.AddRange(RoleColumns.Select(role => Mark(Permissions.For([role]).Contains(permission))));
                return string.Join(" | ", cells);
            })
            .ToList();

        Assert.Equal(expected, TableRows("role-matrix"));
    }

    [Fact]
    public void Endpoint_table_matches_the_controllers()
    {
        var expected = Endpoints().Order(StringComparer.Ordinal).ToList();
        var documented = TableRows("endpoint-access").Order(StringComparer.Ordinal).ToList();

        Assert.Equal(expected, documented);
    }

    [Fact]
    public void Every_permission_in_the_table_is_a_registered_policy_name()
    {
        // A typo in a policy constant would make the attribute fail at runtime only.
        var policies = Endpoints()
            .Select(row => row.Split(" | ")[2])
            .Where(access => access.StartsWith('`'))
            .Select(access => access.Trim('`'));

        Assert.All(policies, policy => Assert.Contains(policy, Permissions.All));
    }

    private static string Mark(bool allowed) => allowed ? "✅" : "—";

    private static IEnumerable<string> Endpoints()
    {
        var controllers = typeof(AuthController).Assembly.GetTypes()
            .Where(type => type.IsClass && !type.IsAbstract && typeof(ControllerBase).IsAssignableFrom(type));

        foreach (var controller in controllers)
        {
            var prefix = controller.GetCustomAttribute<RouteAttribute>()?.Template ?? string.Empty;
            foreach (var action in controller.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
            {
                foreach (var http in action.GetCustomAttributes<HttpMethodAttribute>())
                {
                    var template = string.IsNullOrEmpty(http.Template) ? prefix : $"{prefix}/{http.Template}";
                    var route = "/" + RouteConstraint().Replace(template, "{$1}");
                    foreach (var method in http.HttpMethods)
                    {
                        yield return $"{method} | `{route}` | {Access(controller, action)}";
                    }
                }
            }
        }
    }

    private static string Access(Type controller, MethodInfo action)
    {
        if (action.IsDefined(typeof(AllowAnonymousAttribute)) || controller.IsDefined(typeof(AllowAnonymousAttribute)))
        {
            return "anyone";
        }

        var policy = action.GetCustomAttributes<AuthorizeAttribute>()
            .Concat(controller.GetCustomAttributes<AuthorizeAttribute>())
            .Select(attribute => attribute.Policy)
            .FirstOrDefault(name => !string.IsNullOrEmpty(name));

        return policy is null ? "signed-in adult" : $"`{policy}`";
    }

    /// <summary>Body rows of the table between <c>&lt;!-- name:start --&gt;</c> and <c>&lt;!-- name:end --&gt;</c>.</summary>
    private static List<string> TableRows(string name)
    {
        var text = File.ReadAllText(FindDoc());
        var start = text.IndexOf($"<!-- {name}:start -->", StringComparison.Ordinal);
        var end = text.IndexOf($"<!-- {name}:end -->", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, $"{DocPath} has no {name} markers.");

        return text[start..end]
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith('|'))
            .Skip(2) // header and separator
            .Select(line => string.Join(" | ", line.Trim('|').Split('|').Select(cell => cell.Trim())))
            .ToList();
    }

    private static string FindDoc()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, DocPath);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException($"{DocPath} not found above {AppContext.BaseDirectory}.");
    }

    [GeneratedRegex(@"\{(\w+):[^}]+\}")]
    private static partial Regex RouteConstraint();
}
