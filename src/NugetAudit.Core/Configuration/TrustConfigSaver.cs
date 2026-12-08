using System.Text.Json;
using System.Text.Json.Serialization;
using NugetAudit.Core.Models;
using NugetAudit.Core.Services;

namespace NugetAudit.Core.Configuration;

/// <summary>
/// Saves TrustConfig.json to disk using System.Text.Json.
/// Produces camelCase JSON matching the format expected by TrustConfigLoader and the CLI.
/// Used by the Blazor GUI trust-config editor page.
/// </summary>
public class TrustConfigSaver : ITrustConfigSaver
{
    /// <summary>
    /// Gets the JSON serialization options used when writing TrustConfig.json.
    /// </summary>
    private static JsonSerializerOptions JsonOptions { get; } = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <inheritdoc />
    public void Save(TrustConfig config, string path)
    {
        ArgumentNullException.ThrowIfNull(config);
        var dto = new TrustConfigDto(
            config.TrustedOwners,
            config.TrustedPackages
                .Select(p => new TrustedPackageEntryDto(p.Id, p.Version))
                .ToArray(),
            config.RecentDaysThreshold,
            config.TrustedRecent
                .Select(r => new TrustedRecentEntryDto(r.Id, r.Version, r.AcknowledgedOn, r.Note))
                .ToArray());

        string json = JsonSerializer.Serialize(dto, TrustConfigSaver.JsonOptions);

        string? directory = Path.GetDirectoryName(path);

        if (directory is not null && Directory.Exists(directory) is false)
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, json);
    }

    #region Private DTOs

    /// <summary>
    /// Internal DTO for serializing TrustConfig.json in camelCase format.
    /// </summary>
    private sealed class TrustConfigDto
    {
        /// <summary>Gets the trusted owner account names.</summary>
        [JsonPropertyName("trustedOwners")]
        public string[] TrustedOwners { get; }

        /// <summary>Gets the explicitly trusted package entries.</summary>
        [JsonPropertyName("trustedPackages")]
        public TrustedPackageEntryDto[] TrustedPackages { get; }

        /// <summary>Gets the recent-days threshold for supply chain freshness warnings.</summary>
        [JsonPropertyName("recentDaysThreshold")]
        public int RecentDaysThreshold { get; }

        /// <summary>Gets the recency acknowledgments.</summary>
        [JsonPropertyName("trustedRecent")]
        public TrustedRecentEntryDto[] TrustedRecent { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="TrustConfigDto"/> class.
        /// </summary>
        /// <param name="trustedOwners">The trusted owner account names.</param>
        /// <param name="trustedPackages">The explicitly trusted package entries.</param>
        /// <param name="recentDaysThreshold">The recent-days threshold.</param>
        /// <param name="trustedRecent">The recency acknowledgments.</param>
        public TrustConfigDto(
            string[] trustedOwners,
            TrustedPackageEntryDto[] trustedPackages,
            int recentDaysThreshold,
            TrustedRecentEntryDto[] trustedRecent)
        {
            this.TrustedOwners = trustedOwners;
            this.TrustedPackages = trustedPackages;
            this.RecentDaysThreshold = recentDaysThreshold;
            this.TrustedRecent = trustedRecent;
        }
    }

    /// <summary>
    /// Internal DTO for serializing a single trustedRecent acknowledgment entry in camelCase format.
    /// </summary>
    private sealed class TrustedRecentEntryDto
    {
        /// <summary>Gets the NuGet package identifier.</summary>
        [JsonPropertyName("id")]
        public string Id { get; }

        /// <summary>Gets the accepted version string.</summary>
        [JsonPropertyName("version")]
        public string Version { get; }

        /// <summary>Gets the date the acceptance was recorded (ISO 8601 yyyy-MM-dd); null when unspecified.</summary>
        [JsonPropertyName("acknowledgedOn")]
        public string? AcknowledgedOn { get; }

        /// <summary>Gets the reviewer's note explaining the acceptance; null when unspecified.</summary>
        [JsonPropertyName("note")]
        public string? Note { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="TrustedRecentEntryDto"/> class.
        /// </summary>
        /// <param name="id">The NuGet package identifier.</param>
        /// <param name="version">The accepted version string.</param>
        /// <param name="acknowledgedOn">The date the acceptance was recorded.</param>
        /// <param name="note">The reviewer's note explaining the acceptance.</param>
        public TrustedRecentEntryDto(string id, string version, string? acknowledgedOn, string? note)
        {
            this.Id = id;
            this.Version = version;
            this.AcknowledgedOn = acknowledgedOn;
            this.Note = note;
        }
    }

    /// <summary>
    /// Internal DTO for serializing a single TrustedPackages entry.
    /// </summary>
    private sealed class TrustedPackageEntryDto
    {
        /// <summary>Gets the NuGet package identifier.</summary>
        [JsonPropertyName("id")]
        public string Id { get; }

        /// <summary>Gets the trusted version string.</summary>
        [JsonPropertyName("version")]
        public string Version { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="TrustedPackageEntryDto"/> class.
        /// </summary>
        /// <param name="id">The NuGet package identifier.</param>
        /// <param name="version">The trusted version string.</param>
        public TrustedPackageEntryDto(string id, string version)
        {
            this.Id = id;
            this.Version = version;
        }
    }

    #endregion
}
