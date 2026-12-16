using System.Text.Json;
using NugetAudit.Core.Models;

namespace NugetAudit.Cli.Output;

/// <summary>
/// Formats a <see cref="PreviewRestoreResult"/> as a structured JSON object (metadata plus the
/// resolved package list), either to stdout or to a file. Each package is projected with the
/// shared <see cref="JsonFormatter.ToDto(NugetAudit.Core.Models.PackageInfo)"/> so package objects are identical across commands.
/// </summary>
internal static class PreviewRestoreJsonFormatter
{
    /// <summary>
    /// Serializes a preview-restore result to an indented JSON string.
    /// </summary>
    /// <param name="result">The preview-restore result to serialize.</param>
    /// <returns>The JSON representation.</returns>
    internal static string Serialize(PreviewRestoreResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var added = result.Added
            .OrderBy(p => p.TrustStatus)
            .ThenBy(p => p.DependencyType)
            .ThenBy(p => p.PackageId, StringComparer.OrdinalIgnoreCase)
            .Select(p => JsonFormatter.ToDto(p))
            .ToArray();

        var dto = new
        {
            isApproximate = result.IsApproximate,
            hasTrustConfig = result.HasTrustConfig,
            recentDaysThreshold = result.RecentDaysThreshold,
            privateFeedCount = result.PrivateFeedCount,
            needsReviewCount = result.NeedsReviewCount,
            parseWarnings = result.ParseWarnings,
            directRefs = result.DirectRefs
                .Select(r => new { id = r.Id, version = r.Version, projectFile = r.ProjectFile })
                .ToArray(),
            added,
        };

        return JsonSerializer.Serialize(dto, JsonFormatter.JsonOptions);
    }

    /// <summary>
    /// Writes a preview-restore result as JSON. When <paramref name="outputFile"/> is provided,
    /// writes to the file; otherwise writes to stdout.
    /// </summary>
    /// <param name="result">The preview-restore result.</param>
    /// <param name="outputFile">Optional output file path. Null writes to stdout.</param>
    internal static void Write(PreviewRestoreResult result, string? outputFile)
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
