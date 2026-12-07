namespace CircleShift.Tests.Docs;

/// <summary>Reads the Markdown tables that tests keep in step with the code.</summary>
internal static class DocTables
{
    /// <summary>
    /// Body rows (cells joined with <c>" | "</c>) of the table between
    /// <c>&lt;!-- name:start --&gt;</c> and <c>&lt;!-- name:end --&gt;</c> in a
    /// file under the repository root.
    /// </summary>
    public static List<string> Rows(string docPath, string name)
    {
        var text = File.ReadAllText(Find(docPath));
        var start = text.IndexOf($"<!-- {name}:start -->", StringComparison.Ordinal);
        var end = text.IndexOf($"<!-- {name}:end -->", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, $"{docPath} has no {name} markers.");

        return text[start..end]
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith('|'))
            .Skip(2) // header and separator
            .Select(line => string.Join(" | ", line.Trim('|').Split('|').Select(cell => cell.Trim())))
            .ToList();
    }

    private static string Find(string docPath)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, docPath);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException($"{docPath} not found above {AppContext.BaseDirectory}.");
    }
}
