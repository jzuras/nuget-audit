using System.Text.Json;
using NugetAudit.Core.Models;

namespace NugetAudit.Cli.Output;

/// <summary>
/// Formats a <see cref="PreviewUpdateResult"/> as a structured JSON object (metadata plus the
/// added / changed / removed sections), either to stdout or to a file. Each package is projected
/// with the shared <see cref="JsonFormatter.ToDto(NugetAudit.Core.Models.PackageInfo)"/> so package objects are identical across commands.
/// </summary>
internal static class PreviewUpdateJsonFormatter
{
    /// <summary>
    /// Serializes a preview-update result to an indented JSON string.
    /// </summary>
    /// <param name="result">The preview-update result to serialize.</param>
    /// <returns>The JSON representation.</returns>
    internal static string Serialize(PreviewUpdateResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var added = result.Added
            .OrderBy(p => p.TrustStatus)
            .ThenBy(p => p.DependencyType)
            .ThenBy(p => p.PackageId, StringComparer.OrdinalIgnoreCase)
            .Select(p => JsonFormatter.ToDto(p))
            .ToArray();

        var changed = result.Changed
            .OrderBy(c => c.Package.PackageId, StringComparer.OrdinalIgnoreCase)
            .Select(c => new { oldVersion = c.OldVersion, package = JsonFormatter.ToDto(c.Package) })
            .ToArray();

        var removed = result.Removed
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var dto = new
        {
            action = result.IsNewPackage is true ? "Add" : "Update",
            resolvedVersion = result.ResolvedVersion,
            versionNote = result.VersionNote,
            isNewPackage = result.IsNewPackage,
            isApproximate = result.IsApproximate,
            isPrivateToPublicTransition = result.IsPrivateToPublicTransition,
            isPartialResult = result.IsPartialResult,
            partialResultReason = result.PartialResultReason,
            hasTrustConfig = result.HasTrustConfig,
            recentDaysThreshold = result.RecentDaysThreshold,
            added,
            changed,
            removed,
        };

        return JsonSerializer.Serialize(dto, JsonFormatter.JsonOptions);
    }

    /// <summary>
    /// Writes a preview-update result as JSON. When <paramref name="outputFile"/> is provided,
    /// writes to the file; otherwise writes to stdout.
    /// </summary>
    /// <param name="result">The preview-update result.</param>
    /// <param name="outputFile">Optional output file path. Null writes to stdout.</param>
    internal static void Write(PreviewUpdateResult result, string? outputFile)
    {
        string json = Serialize(result);

        if (outputFile is not null)
        {
            OutputFileWriter.Write(outputFile, json, "JSON");
        }
        else
        {
            Console.WriteLine(json);
        }
    }
}
