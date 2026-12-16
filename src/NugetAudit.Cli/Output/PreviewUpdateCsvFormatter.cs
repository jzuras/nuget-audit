using NugetAudit.Core.Models;

namespace NugetAudit.Cli.Output;

/// <summary>
/// Formats a <see cref="PreviewUpdateResult"/> as a flat CSV, either to stdout or to a file.
/// The three sections (added / changed / removed) are merged into one table distinguished by a
/// leading <c>ChangeType</c> column and an <c>OldVersion</c> column; the remaining columns are the
/// shared audit column set (<see cref="CsvFormatter.Header"/>) so rows align across commands.
/// Removed rows carry only the package ID (all other audit columns blank).
/// </summary>
internal static class PreviewUpdateCsvFormatter
{
    /// <summary>
    /// Gets the CSV header line: the two preview-specific columns followed by the audit columns.
    /// </summary>
    private static string Header { get; } = "ChangeType,OldVersion," + CsvFormatter.Header;

    /// <summary>
    /// Serializes a preview-update result to a CSV string (header plus one line per package,
    /// terminated by a trailing newline).
    /// </summary>
    /// <param name="result">The preview-update result to serialize.</param>
    /// <returns>The CSV representation.</returns>
    internal static string Serialize(PreviewUpdateResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var lines = new List<string> { PreviewUpdateCsvFormatter.Header };

        // Added rows use the same three-key sort as the JSON formatter and the shared audit CSV
        // (TrustStatus, then DependencyType, then PackageId) so the row order is identical across
        // --format csv and --format json for the same result.
        var sortedAdded = result.Added
            .OrderBy(p => p.TrustStatus)
            .ThenBy(p => p.DependencyType)
            .ThenBy(p => p.PackageId, StringComparer.OrdinalIgnoreCase);

        foreach (var pkg in sortedAdded)
        {
            lines.Add($"Added,,{CsvFormatter.ToCsvLine(pkg)}");
        }

        foreach (var entry in result.Changed.OrderBy(c => c.Package.PackageId, StringComparer.OrdinalIgnoreCase))
        {
            lines.Add($"Changed,{CsvFormatter.CsvEscape(entry.OldVersion)},{CsvFormatter.ToCsvLine(entry.Package)}");
        }

        foreach (string id in result.Removed.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            lines.Add($"Removed,,{CsvFormatter.IdOnlyLine(id)}");
        }

        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }

    /// <summary>
    /// Writes a preview-update result as CSV. When <paramref name="outputFile"/> is provided,
    /// writes to the file; otherwise writes to stdout.
    /// </summary>
    /// <param name="result">The preview-update result.</param>
    /// <param name="outputFile">Optional output file path. Null writes to stdout.</param>
    internal static void Write(PreviewUpdateResult result, string? outputFile)
    {
        string csv = Serialize(result);

        if (outputFile is not null)
        {
            OutputFileWriter.Write(outputFile, csv, "CSV");
        }
        else
        {
            Console.Write(csv);
        }
    }
}
