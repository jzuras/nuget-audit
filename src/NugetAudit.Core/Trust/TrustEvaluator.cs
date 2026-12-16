using NugetAudit.Core.Models;
using NugetAudit.Core.Services;

namespace NugetAudit.Core.Trust;

/// <summary>
/// Evaluates the trust status of a NuGet package based on registration data, search results,
/// and the configured trust policy. This is a pure function with no external dependencies.
/// </summary>
public class TrustEvaluator : ITrustEvaluator
{
    /// <inheritdoc />
    public TrustStatus Evaluate(PackageRegistrationData data, SearchResult? search, TrustConfig config)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(config);
        if (search is null)
        {
            // Search API returned no result — fall back to TrustedPackages list check.
            return TestTrustedPackage(data.PackageId, data.Version, config);
        }

        if (search.Verified is true)
        {
            if (FindTrustedOwner(search.Owners, config) is not null)
            {
                return TrustStatus.TrustedOwner;
            }

            // Owner not in trustedOwners — check if this specific package+version was explicitly approved.
            var idMatches = config.TrustedPackages
                .Where(p => string.Equals(p.Id, data.PackageId, StringComparison.OrdinalIgnoreCase))
                .ToArray();

            if (idMatches.Length > 0)
            {
                return idMatches.Any(p => p.Version == data.Version) is true
                    ? TrustStatus.TrustedPackage
                    : TrustStatus.VersionChanged;
            }

            return TrustStatus.VerifiedUnknownOwner;
        }

        // Package is not verified — check TrustedPackages list.
        return TestTrustedPackage(data.PackageId, data.Version, config);
    }

    /// <summary>
    /// Returns the first owner in <paramref name="owners"/> that is present in the configured
    /// trusted-owners list (case-insensitive), or <see langword="null"/> when no owner is trusted.
    /// This is the single source of truth for owner-trust matching, shared by <see cref="Evaluate"/>
    /// (to decide the trust status) and the audit pipeline (to display which owner earned the trust).
    /// </summary>
    /// <param name="owners">The owner names returned by the NuGet Search API.</param>
    /// <param name="config">The loaded trust configuration.</param>
    /// <returns>The matched trusted owner name, or <see langword="null"/> if none of the owners is trusted.</returns>
    public static string? FindTrustedOwner(string[] owners, TrustConfig config)
    {
        ArgumentNullException.ThrowIfNull(owners);
        ArgumentNullException.ThrowIfNull(config);

        return owners.FirstOrDefault(owner =>
            config.TrustedOwners.Any(trusted =>
                string.Equals(trusted, owner, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// Checks a package ID and version against the TrustedPackages entries in the configuration.
    /// Returns TrustedPackage for an exact ID+version match, VersionChanged if the ID matches
    /// but the version differs, and Untrusted if the ID is not in the list.
    /// </summary>
    /// <param name="packageId">The NuGet package identifier.</param>
    /// <param name="version">The resolved concrete version string.</param>
    /// <param name="config">The loaded trust configuration.</param>
    /// <returns>The resulting <see cref="TrustStatus"/> for this package.</returns>
    private static TrustStatus TestTrustedPackage(string packageId, string version, TrustConfig config)
    {
        var idMatches = config.TrustedPackages
            .Where(p => string.Equals(p.Id, packageId, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (idMatches.Length == 0)
        {
            return TrustStatus.Untrusted;
        }

        if (idMatches.Any(p => p.Version == version) is true)
        {
            return TrustStatus.TrustedPackage;
        }

        return TrustStatus.VersionChanged;
    }
}
