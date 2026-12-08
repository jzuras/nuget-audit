using NugetAudit.Cli.Commands;
using NugetAudit.Core.Models;

namespace NugetAudit.Cli.Tests;

/// <summary>
/// Unit tests for the offline-testable parts of <see cref="TrustRecentCommand"/>. The add and clean
/// paths are network-backed (they evaluate against nuget.org / run a full audit) and are covered by
/// the integration (KTC) suite instead.
/// </summary>
public sealed class TrustRecentCommandTests
{
    #region Helpers

    /// <summary>Builds a config with the given trusted packages (benign owners/threshold/recent).</summary>
    /// <param name="packages">The trusted package entries.</param>
    /// <returns>A trust configuration.</returns>
    private static TrustConfig Config(params TrustedPackageEntry[] packages) =>
        new([], packages, 14, []);

    #endregion

    #region UpsertTrustedPackage

    /// <summary>
    /// Upserting a brand-new id appends a trusted-package entry.
    /// </summary>
    [Fact]
    public void Upsert_NewId_Appends()
    {
        TrustConfig result = TrustRecentCommand.UpsertTrustedPackage(
            TrustRecentCommandTests.Config(), "Polly", "7.2.4");

        Assert.Single(result.TrustedPackages);
        Assert.Equal("Polly", result.TrustedPackages[0].Id);
        Assert.Equal("7.2.4", result.TrustedPackages[0].Version);
    }

    /// <summary>
    /// Upserting an id that already exists at a different version replaces the version (resolves VersionChanged).
    /// </summary>
    [Fact]
    public void Upsert_ExistingIdDifferentVersion_ReplacesVersion()
    {
        TrustConfig result = TrustRecentCommand.UpsertTrustedPackage(
            TrustRecentCommandTests.Config(new TrustedPackageEntry("Polly", "7.0.0")), "Polly", "7.2.4");

        Assert.Single(result.TrustedPackages);
        Assert.Equal("7.2.4", result.TrustedPackages[0].Version);
    }

    /// <summary>
    /// Upserting removes the init EXAMPLE.PACKAGE placeholder when adding the first real entry.
    /// </summary>
    [Fact]
    public void Upsert_RemovesExamplePlaceholder()
    {
        TrustConfig result = TrustRecentCommand.UpsertTrustedPackage(
            TrustRecentCommandTests.Config(new TrustedPackageEntry("EXAMPLE.PACKAGE", "1.0.0")), "Polly", "7.2.4");

        Assert.Single(result.TrustedPackages);
        Assert.Equal("Polly", result.TrustedPackages[0].Id);
    }

    /// <summary>
    /// Upserting matches the id case-insensitively, preserving the existing entry's casing.
    /// </summary>
    [Fact]
    public void Upsert_CaseInsensitiveId_PreservesExistingCasing()
    {
        TrustConfig result = TrustRecentCommand.UpsertTrustedPackage(
            TrustRecentCommandTests.Config(new TrustedPackageEntry("Polly", "7.0.0")), "polly", "7.2.4");

        Assert.Single(result.TrustedPackages);
        Assert.Equal("Polly", result.TrustedPackages[0].Id);
        Assert.Equal("7.2.4", result.TrustedPackages[0].Version);
    }

    #endregion
}
