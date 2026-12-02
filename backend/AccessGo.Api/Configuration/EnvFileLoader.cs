namespace AccessGo.Api.Configuration;

/// <summary>
/// Loads key=value pairs from a .env file into configuration without overriding OS environment variables.
/// </summary>
public static class EnvFileLoader
{
    public static Dictionary<string, string?> LoadFirstAvailable(string contentRootPath)
    {
        string[] candidates =
        [
            Path.Combine(contentRootPath, ".env"),
            Path.GetFullPath(Path.Combine(contentRootPath, "..", ".env")),
            Path.Combine(Directory.GetCurrentDirectory(), ".env")
        ];

        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var path = candidates.FirstOrDefault(File.Exists);
        if (path is null)
        {
            return values;
        }

        foreach (var rawLine in File.ReadLines(path))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith('#'))
            {
                continue;
            }

            if (line.StartsWith("export ", StringComparison.Ordinal))
            {
                line = line[7..].TrimStart();
            }

            var eqIndex = line.IndexOf('=');
            if (eqIndex <= 0)
            {
                continue;
            }

            var key = line[..eqIndex].Trim();
            var value = line[(eqIndex + 1)..].Trim();

            if (value.Length >= 2 &&
                ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
            {
                value = value[1..^1];
            }

            values[key] = value;
        }

        return values;
    }
}
