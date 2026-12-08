using NugetAudit.Core.Models;
using Spectre.Console;

namespace NugetAudit.Cli.Commands;

/// <summary>
/// Shared utility methods and constants used across CLI command classes.
/// </summary>
internal static class CommandHelpers
{
    /// <summary>
    /// Gets the set of trust statuses that require user review.
    /// </summary>
    internal static HashSet<TrustStatus> NeedsReview { get; } =
    [
        TrustStatus.Untrusted,
        TrustStatus.VersionChanged,
        TrustStatus.VerifiedUnknownOwner,
    ];


    /// <summary>
    /// Resolves the full path to TrustConfig.json.
    /// Prefers an explicit --trust-config value; falls back to deriving from --path.
    /// </summary>
    /// <param name="path">The --path option value.</param>
    /// <param name="trustConfigPath">The --trust-config option value, or null.</param>
    /// <returns>The absolute path to TrustConfig.json.</returns>
    internal static string ResolveTrustConfigPath(string path, string? trustConfigPath)
    {
        if (trustConfigPath is not null)
        {
            string fullTrust = Path.GetFullPath(trustConfigPath.TrimEnd());

            if (Directory.Exists(fullTrust) is true)
            {
                return Path.Combine(fullTrust, "TrustConfig.json");
            }

            return fullTrust;
        }

        string fullPath = Path.GetFullPath(path.TrimEnd());

        if (File.Exists(fullPath) is true)
        {
            string dir = Path.GetDirectoryName(fullPath) ?? fullPath;
            return Path.Combine(dir, "TrustConfig.json");
        }

        return Path.Combine(fullPath, "TrustConfig.json");
    }

    /// <summary>
    /// Returns true when a path value contains a quote character, which indicates the
    /// Windows trailing-backslash quoting problem ("C:\path\" escapes the closing quote).
    /// </summary>
    /// <param name="path">The path string to inspect; null returns false.</param>
    /// <returns><see langword="true"/> when <paramref name="path"/> contains a double-quote character.</returns>
    internal static bool HasQuotedTrailingBackslash(string? path) =>
        path is not null && path.Contains('"', StringComparison.Ordinal);

    /// <summary>
    /// Renders the error message for the Windows trailing-backslash quoting problem.
    /// </summary>
    internal static void RenderTrailingBackslashError()
    {
        AnsiConsole.MarkupLine("[red]Error: A path argument contains an unexpected quote character.[/]");
        AnsiConsole.MarkupLine(
            "[yellow]  On Windows, a trailing backslash in a quoted path (\"C:\\path\\\") escapes the closing[/]");
        AnsiConsole.MarkupLine(
            "[yellow]  quote and corrupts subsequent arguments. Use \"C:\\path\" or \"C:\\path\\\\\" instead.[/]");
    }

    /// <summary>
    /// Classifies the recency acknowledgments in an audit result into the three categories used by both
    /// the acknowledgment health report and <c>trust-recent --clean</c>:
    /// <list type="bullet">
    /// <item><b>AgedOut</b> — the acknowledged version is present but now outside the recency window (ack is inert).</item>
    /// <item><b>Orphaned</b> — the acknowledged (id, version) is no longer referenced in the solution.</item>
    /// <item><b>Dangling</b> — the acknowledged version is within the window but the package is still untrusted,
    /// so the acknowledgment alone cannot make it pass (likely a hand-edited, incomplete acceptance).</item>
    /// </list>
    /// AgedOut and Orphaned are safe to remove; Dangling must be completed or removed by the user.
    /// </summary>
    /// <param name="result">The audit result (packages carry resolved trust and recency status).</param>
    /// <returns>The three classified lists; healthy acknowledgments appear in none of them.</returns>
    internal static (List<TrustedRecentEntry> AgedOut, List<TrustedRecentEntry> Orphaned, List<TrustedRecentEntry> Dangling)
        ClassifyAcknowledgments(AuditResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var agedOut = new List<TrustedRecentEntry>();
        var orphaned = new List<TrustedRecentEntry>();
        var dangling = new List<TrustedRecentEntry>();

        foreach (var entry in result.TrustedRecent)
        {
            var pkg = result.Packages.FirstOrDefault(p =>
                string.Equals(p.PackageId, entry.Id, StringComparison.OrdinalIgnoreCase)
                && string.Equals(p.Version, entry.Version, StringComparison.Ordinal));

            if (pkg is null)
            {
                orphaned.Add(entry);
            }
            else if (pkg.RecencyStatus is RecencyStatus.NotApplicable && pkg.Published is not null)
            {
                // Genuinely outside the window (publish date known and older than the threshold).
                agedOut.Add(entry);
            }
            else if (pkg.RecencyStatus is RecencyStatus.NotApplicable)
            {
                // RecencyStatus is NotApplicable because the publish date could NOT be resolved
                // (transient nuget.org failure, private/unlisted feed) -- NOT because the version aged
                // out. Keep the acknowledgment rather than destroying it (and its audit-trail note) on
                // what may be a transient condition. It is neither aged, orphaned, nor dangling.
            }
            else if (CommandHelpers.NeedsReview.Contains(pkg.TrustStatus) is true)
            {
                dangling.Add(entry);
            }
        }

        return (agedOut, orphaned, dangling);
    }
}
