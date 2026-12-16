using System.Globalization;
using NugetAudit.Core.Models;

namespace NugetAudit.Cli.Output;

/// <summary>
/// Formats audit results as CSV, either to stdout or to a file.
/// </summary>
internal static class CsvFormatter
{
    /// <summary>
    /// Gets the CSV header line. Shared with the preview CSV formatters so the per-package
    /// columns are identical across the <c>audit</c>, <c>preview-restore</c>, and
    /// <c>preview-update</c> commands.
    /// </summary>
    internal static string Header { get; } =
        "DependencyType,PackageId,Version,Authors,Owners,Verified,TrustStatus,LicenseExpression,LicenseUrl,IsDeprecated,HasVulnerabilities,Published,ProjectUrl,ExecutableContent";

    /// <summary>
    /// Writes audit results as CSV. When <paramref name="outputFile"/> is provided,
    /// writes to the file; otherwise writes to stdout.
    /// </summary>
    /// <param name="packages">The packages to format.</param>
    /// <param name="outputFile">Optional output file path. Null writes to stdout.</param>
    public static void Write(IEnumerable<PackageInfo> packages, string? outputFile)
    {
        var sorted = packages
            .OrderBy(p => p.TrustStatus)
            .ThenBy(p => p.DependencyType)
            .ThenBy(p => p.PackageId, StringComparer.OrdinalIgnoreCase);

        var lines = new List<string> { CsvFormatter.Header };

        foreach (var pkg in sorted)
        {
            lines.Add(ToCsvLine(pkg));
        }

        if (outputFile is not null)
        {
            OutputFileWriter.Write(outputFile, string.Join(Environment.NewLine, lines) + Environment.NewLine, "CSV");
        }
        else
        {
            foreach (string line in lines)
            {
                Console.WriteLine(line);
            }
        }
    }

    /// <summary>
    /// Produces an audit-column CSV line with only the <c>PackageId</c> field populated and all
    /// other fields empty. Used for <c>preview-update</c> Removed rows, which carry only an ID.
    /// The field count is locked to <see cref="Header"/> so the rows stay column-aligned.
    /// </summary>
    /// <param name="packageId">The package ID to place in the PackageId column.</param>
    /// <returns>A CSV line with the audit column count, only PackageId populated.</returns>
    internal static string IdOnlyLine(string packageId)
    {
        int columnCount = CsvFormatter.Header.Split(',').Length;
        var fields = new string[columnCount];
        Array.Fill(fields, string.Empty);

        // PackageId is the second column (index 1) in Header.
        fields[1] = CsvEscape(packageId);

        return string.Join(",", fields);
    }

    /// <summary>
    /// Converts a single <see cref="PackageInfo"/> to a CSV line.
    /// Fields containing commas or quotes are quoted and escaped.
    /// </summary>
    /// <param name="pkg">The package to format.</param>
    /// <returns>A CSV-formatted string for the package.</returns>
    internal static string ToCsvLine(PackageInfo pkg)
    {
        string owners = string.Join("|", pkg.Owners);
        string published = pkg.Published?.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) ?? string.Empty;

        string executableContent = pkg.ExecutableContent is null
            ? "?"
            : pkg.ExecutableContent.Length == 0
                ? "-"
                : string.Join("|", pkg.ExecutableContent);

        return string.Join(",",
            CsvEscape(pkg.DependencyType.ToString()),
            CsvEscape(pkg.PackageId),
            CsvEscape(pkg.Version),
            CsvEscape(pkg.Authors),
            CsvEscape(owners),
            pkg.Verified?.ToString() ?? string.Empty,
            CsvEscape(pkg.TrustStatus.ToString()),
            CsvEscape(pkg.LicenseExpression ?? string.Empty),
            CsvEscape(pkg.LicenseUrl ?? string.Empty),
            pkg.IsDeprecated.ToString(),
            pkg.HasVulnerabilities.ToString(),
            CsvEscape(published),
            CsvEscape(pkg.ProjectUrl ?? string.Empty),
            CsvEscape(executableContent));
    }

    /// <summary>
    /// Escapes a value for CSV. Two protections are applied: (1) a leading formula character
    /// (<c>= + - @</c>, tab, or carriage return) is prefixed with a single quote to neutralize
    /// spreadsheet formula/DDE injection (CWE-1236), since Excel/LibreOffice/Sheets execute such a
    /// cell as a formula; (2) the value is wrapped in quotes (with embedded quotes doubled) when it
    /// contains a comma, quote, or any line break (LF or bare CR).
    /// </summary>
    /// <param name="value">The value to escape.</param>
    /// <returns>The CSV-safe value.</returns>
    internal static string CsvEscape(string value)
    {
        // Formula/DDE injection guard (CWE-1236): prefix a formula-leading cell with a single quote
        // so spreadsheet apps treat the whole cell as literal text. The apostrophe is not displayed
        // in Excel. See the OWASP CSV Injection Prevention guidance. The trigger set is OWASP's
        // canonical list; only value[0] is checked because a formula executes only when the trigger
        // is the literal first character the spreadsheet sees -- a leading space/BOM already defeats
        // evaluation the same way this prefix does, which is why whitespace is not in the set.
        if (value.Length > 0 && "=+-@\t\r".Contains(value[0], StringComparison.Ordinal))
        {
            value = "'" + value;
        }

        // Structural escaping: quote and double embedded quotes when the field contains a delimiter,
        // a quote, or any line break -- a lone CR (no LF) can otherwise split a row for some parsers.
        if (value.Contains(',', StringComparison.Ordinal)
            || value.Contains('"', StringComparison.Ordinal)
            || value.Contains('\n', StringComparison.Ordinal)
            || value.Contains('\r', StringComparison.Ordinal))
        {
            return $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        }

        return value;
    }
}
