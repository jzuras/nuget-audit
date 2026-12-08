namespace NugetAudit.Core.Configuration;

/// <summary>
/// Resolves the path to TrustConfig.json from a target path and an optional explicit override.
/// </summary>
internal static class TrustConfigPathResolver
{
    /// <summary>
    /// Returns the full path to TrustConfig.json.
    /// When <paramref name="trustConfigPath"/> is provided, resolves it directly.
    /// Otherwise derives the location from <paramref name="targetPath"/>: if it is a file, uses its
    /// directory, if it is a directory, uses it directly — then walks up from there to locate the
    /// nearest TrustConfig.json so a per-project audit can discover a solution-root config without
    /// an explicit <c>--trust-config</c>. Falls back to the target directory when none is found.
    /// </summary>
    /// <param name="targetPath">The --path option value (file or directory).</param>
    /// <param name="trustConfigPath">Optional explicit --trust-config path; null to derive from targetPath.</param>
    /// <returns>The absolute path to TrustConfig.json.</returns>
    internal static string Resolve(string targetPath, string? trustConfigPath)
    {
        if (string.IsNullOrWhiteSpace(trustConfigPath) is false)
        {
            string full = Path.GetFullPath(trustConfigPath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return Directory.Exists(full) is true
                ? Path.Combine(full, "TrustConfig.json")
                : full;
        }

        string fullPath = Path.GetFullPath(targetPath);
        string startDir = File.Exists(fullPath) is true
            ? Path.GetDirectoryName(fullPath) ?? fullPath
            : fullPath;

        // Walk up from the target directory to find the nearest TrustConfig.json, so an audit
        // scoped to a project subfolder (--path pointing at a .csproj) picks up a solution-root
        // TrustConfig.json. The directory the target lives in is checked first, so behaviour is
        // unchanged when a config sits beside the target. The search is bounded at the first
        // repository boundary — a directory holding a .sln/.slnx or a .git — and never looks above
        // it, because anything above is outside this solution/repo's trust scope. The boundary is
        // what prevents a stray config higher up the tree (e.g. in a home directory) from being
        // silently adopted, including for a loose project that belongs to no solution file.
        string? dir = startDir;

        while (string.IsNullOrEmpty(dir) is false)
        {
            string candidate = Path.Combine(dir, "TrustConfig.json");

            if (File.Exists(candidate) is true)
            {
                return candidate;
            }

            if (IsSearchBoundary(dir) is true)
            {
                break;
            }

            string? parent = Path.GetDirectoryName(dir);

            if (string.Equals(parent, dir, StringComparison.Ordinal) is true)
            {
                break;
            }

            dir = parent;
        }

        // None found at or below the solution root: return the default location at the target
        // directory. A missing file is treated by the loader as "no trusted owners/packages".
        return Path.Combine(startDir, "TrustConfig.json");
    }

    /// <summary>
    /// Returns true if the directory is a repository boundary that bounds the upward
    /// TrustConfig.json search: a solution root (holds a <c>.sln</c>/<c>.slnx</c>) or a repository
    /// root (holds <c>.git</c>, which is a directory in a normal clone and a file in worktrees/
    /// submodules). The search never looks above such a directory.
    /// </summary>
    /// <param name="dir">The directory to inspect.</param>
    /// <returns>True if the directory is a solution or repository root.</returns>
    private static bool IsSearchBoundary(string dir)
    {
        try
        {
            if (Directory.EnumerateFiles(dir, "*.sln").Any()
                || Directory.EnumerateFiles(dir, "*.slnx").Any())
            {
                return true;
            }

            string gitMarker = Path.Combine(dir, ".git");
            return Directory.Exists(gitMarker) is true || File.Exists(gitMarker) is true;
        }
        catch
        {
            return false;
        }
    }
}
