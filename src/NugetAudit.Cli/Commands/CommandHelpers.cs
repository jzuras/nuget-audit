using NugetAudit.Core.Models;
using Spectre.Console;

namespace NugetAudit.Cli.Commands;

/// <summary>
/// Shared utility methods and constants used across CLI command classes.
/// </summary>
internal static class CommandHelpers
{
    /// <summary>
    /// Gets an <see cref="IAnsiConsole"/> that writes to standard error. Error and failure
    /// diagnostics are emitted here (not to the default stdout console) so that a command whose
    /// stdout is consumed as data -- <c>audit</c>, <c>preview-restore</c>, <c>preview-update</c>
    /// with <c>--format csv|json</c> -- keeps stdout clean for redirection and piping. Spectre
    /// detects the stderr stream's capabilities, so styling is preserved on a terminal and stripped
    /// when redirected. Report content, <c>--check</c>/<c>--msbuild</c> output, and success messages
    /// are NOT routed here -- they remain on stdout.
    /// </summary>
    internal static IAnsiConsole ErrorConsole { get; } =
        AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(Console.Error) });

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
        CommandHelpers.ErrorConsole.MarkupLine("[red]Error: A path argument contains an unexpected quote character.[/]");
        CommandHelpers.ErrorConsole.MarkupLine(
            "[yellow]  On Windows, a trailing backslash in a quoted path (\"C:\\path\\\") escapes the closing[/]");
        CommandHelpers.ErrorConsole.MarkupLine(
            "[yellow]  quote and corrupts subsequent arguments. Use \"C:\\path\" or \"C:\\path\\\\\" instead.[/]");
    }

    /// <summary>
    /// Validates the <c>--format</c> and <c>--output</c> option combination shared by the
    /// <c>audit</c>, <c>preview-restore</c>, and <c>preview-update</c> commands. Rejects an
    /// unknown format (anything other than table/csv/json) and rejects <c>--output</c> with the
    /// table format (table output cannot be written to a file; shell redirection should be used).
    /// Error messages are rendered here so callers only need to act on the returned exit code.
    /// </summary>
    /// <param name="format">The requested output format.</param>
    /// <param name="outputFile">The requested output file path, or null when writing to stdout.</param>
    /// <returns><see langword="null"/> when the combination is valid; otherwise the process exit code (2) to return.</returns>
    internal static int? ValidateFormatAndOutput(string format, string? outputFile)
    {
        // An unrecognized format would otherwise fall through a renderer's default to the table
        // renderer, silently ignoring --output (data loss) and exiting 0.
        if (string.Equals(format, "table", StringComparison.OrdinalIgnoreCase) is false
            && string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase) is false
            && string.Equals(format, "json", StringComparison.OrdinalIgnoreCase) is false)
        {
            CommandHelpers.ErrorConsole.MarkupLine($"[red]Error: unknown --format '{Markup.Escape(format)}'. Valid values: table, csv, json.[/]");
            return 2;
        }

        bool isTableFormat = string.Equals(format, "table", StringComparison.OrdinalIgnoreCase);

        if (outputFile is not null && isTableFormat is true)
        {
            CommandHelpers.ErrorConsole.MarkupLine("[red]Error: --output requires --format csv or --format json. Table output cannot be written to a file.[/]");
            CommandHelpers.ErrorConsole.MarkupLine("[yellow]  Use shell redirection instead: nuget-audit [[command]] [[options]] > out.txt[/]");
            return 2;
        }

        return null;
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
