namespace Jatotrainer.Core.Builders;

internal static class SmAssetResolver
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".webp"
    };

    public static string? Resolve(string folder, string? name, bool required,
        bool includeExternal, List<string> warnings, bool detectImage = false)
    {
        try
        {
            var chartRoot = Path.GetFullPath(folder);
            var packRoot = Directory.GetParent(chartRoot)?.FullName ?? chartRoot;
            var allowedRoot = includeExternal ? packRoot : chartRoot;
            if (!string.IsNullOrWhiteSpace(name))
            {
                var relative = name.Trim().Replace('\\', Path.DirectorySeparatorChar)
                    .Replace('/', Path.DirectorySeparatorChar);
                var path = Path.GetFullPath(Path.Combine(chartRoot, relative));
                if (!IsAllowed(allowedRoot, path))
                {
                    warnings.Add($"Attachment outside allowed folder omitted: {name}");
                }
                else if (File.Exists(path))
                {
                    return path;
                }

                // Never follow a rejected reference elsewhere on disk. Search only
                // the explicitly allowed tree, and accept a unique basename match.
                var basename = Path.GetFileName(relative);
                var matches = Files(allowedRoot)
                    .Where(p => string.Equals(Path.GetFileName(p), basename, StringComparison.OrdinalIgnoreCase))
                    .Take(2).ToArray();
                if (matches.Length == 1) return matches[0];
                if (matches.Length > 1)
                    warnings.Add($"Ambiguous attachment filename omitted: {basename}");
            }
            else if (detectImage)
            {
                // Prefer conventional background names, then the largest image by bytes.
                return Files(chartRoot, recursive: false)
                    .Where(p => ImageExtensions.Contains(Path.GetExtension(p)))
                    .OrderByDescending(p => Path.GetFileNameWithoutExtension(p).Contains("bg", StringComparison.OrdinalIgnoreCase)
                        || Path.GetFileNameWithoutExtension(p).Contains("background", StringComparison.OrdinalIgnoreCase))
                    .ThenByDescending(p => new FileInfo(p).Length)
                    .ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            if (required) throw new IOException($"Unable to resolve required audio: {name}", ex);
            warnings.Add($"Optional attachment omitted ({name}): {ex.Message}");
            return null;
        }

        if (required) throw new FileNotFoundException($"Missing or disallowed required audio attachment: {name}");
        if (!string.IsNullOrWhiteSpace(name)) warnings.Add($"Optional attachment missing or skipped: {name}");
        return null;
    }

    private static bool IsAllowed(string root, string path)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        if (!string.Equals(root, path, comparison) && !path.StartsWith(prefix, comparison)) return false;
        // Reject links in every existing path component, including parent folders.
        // A lexical pack boundary alone does not constrain symlink/junction targets.
        for (var current = path; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
        {
            if ((File.Exists(current) || Directory.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                return false;
        }
        return true;
    }

    private static IEnumerable<string> Files(string root, bool recursive = true)
    {
        if (!Directory.Exists(root) || !IsAllowed(root, root)) return [];
        return Directory.EnumerateFiles(root, "*", new EnumerationOptions
        {
            RecurseSubdirectories = recursive,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            MatchType = MatchType.Simple
        }).Where(p => IsAllowed(root, p));
    }
}
