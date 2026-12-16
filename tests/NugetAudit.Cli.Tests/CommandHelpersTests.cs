using NugetAudit.Cli.Commands;
using NugetAudit.Core.Models;

namespace NugetAudit.Cli.Tests;

/// <summary>
/// Unit tests for <see cref="CommandHelpers.ClassifyAcknowledgments"/> — the shared classifier used by
/// both the acknowledgment health report and <c>trust-recent --clean</c>.
/// </summary>
public sealed class CommandHelpersTests
{
    #region Helpers

    /// <summary>
    /// Builds a package with the given id/version, trust, and recency status; other fields are benign.
    /// </summary>
    /// <param name="id">The package id.</param>
    /// <param name="version">The package version.</param>
    /// <param name="trustStatus">The trust status.</param>
    /// <param name="recencyStatus">The recency status.</param>
    /// <param name="published">The publication date; null models an unresolved date (transient/private feed).</param>
    /// <returns>A package info.</returns>
    private static PackageInfo Pkg(
        string id,
        string version,
        TrustStatus trustStatus,
        RecencyStatus recencyStatus,
        DateTimeOffset? published = null) =>
        new(
            PackageId: id,
            Version: version,
            Authors: "a",
            Owners: ["o"],
            Verified: true,
            TrustStatus: trustStatus,
            Description: null,
            ProjectUrl: null,
            LicenseExpression: null,
            LicenseUrl: null,
            Published: published,
            IsDeprecated: false,
            HasVulnerabilities: false,
            DependencyType: DependencyType.Direct,
            ExecutableContent: null,
            Projects: null,
            RecencyStatus: recencyStatus);

    /// <summary>
    /// Builds a result from the given packages and acknowledgments (benign setup state).
    /// </summary>
    /// <param name="packages">Resolved packages.</param>
    /// <param name="trustedRecent">Recency acknowledgments.</param>
    /// <returns>An audit result.</returns>
    private static AuditResult Result(PackageInfo[] packages, TrustedRecentEntry[] trustedRecent) =>
        new(
            packages,
            PackageSourceMappingStatus.Configured,
            LockFileStatus.LockedAndEnforced,
            TotalProjects: 1,
            TrustedRecent: trustedRecent);

    /// <summary>Builds an acknowledgment entry with a benign note/date.</summary>
    /// <param name="id">The package id.</param>
    /// <param name="version">The accepted version.</param>
    /// <returns>An acknowledgment entry.</returns>
    private static TrustedRecentEntry Ack(string id, string version) =>
        new(id, version, "2026-12-03", "reviewed");

    #endregion

    #region Tests

    /// <summary>
    /// An acknowledgment whose package is not in the resolved set is classified as orphaned.
    /// </summary>
    [Fact]
    public void Classify_NoMatchingPackage_IsOrphaned()
    {
        var result = CommandHelpersTests.Result(
            [CommandHelpersTests.Pkg("Other", "1.0.0", TrustStatus.TrustedOwner, RecencyStatus.NotApplicable)],
            [CommandHelpersTests.Ack("Gone", "9.9.9")]);

        var (aged, orphaned, dangling) = CommandHelpers.ClassifyAcknowledgments(result);

        Assert.Empty(aged);
        Assert.Single(orphaned);
        Assert.Empty(dangling);
        Assert.Equal("Gone", orphaned[0].Id);
    }

    /// <summary>
    /// An acknowledgment whose package is present with a KNOWN publish date but outside the window
    /// is classified as aged-out.
    /// </summary>
    [Fact]
    public void Classify_PackageOutsideWindow_WithKnownDate_IsAgedOut()
    {
        var result = CommandHelpersTests.Result(
            [CommandHelpersTests.Pkg("Polly", "7.2.4", TrustStatus.TrustedOwner, RecencyStatus.NotApplicable, DateTimeOffset.UtcNow.AddYears(-2))],
            [CommandHelpersTests.Ack("Polly", "7.2.4")]);

        var (aged, orphaned, dangling) = CommandHelpers.ClassifyAcknowledgments(result);

        Assert.Single(aged);
        Assert.Empty(orphaned);
        Assert.Empty(dangling);
        Assert.Equal("Polly", aged[0].Id);
    }

    /// <summary>
    /// An acknowledgment whose package has NotApplicable recency because its publish date is UNRESOLVED
    /// (null — e.g. a transient lookup failure or a private/unlisted feed) is NOT aged out; it is kept,
    /// so a flaky --clean run never destroys a still-valid acknowledgment and its audit-trail note.
    /// </summary>
    [Fact]
    public void Classify_PackageWithUnresolvedDate_IsKept_NotAgedOut()
    {
        var result = CommandHelpersTests.Result(
            [CommandHelpersTests.Pkg("Polly", "7.2.4", TrustStatus.TrustedOwner, RecencyStatus.NotApplicable, published: null)],
            [CommandHelpersTests.Ack("Polly", "7.2.4")]);

        var (aged, orphaned, dangling) = CommandHelpers.ClassifyAcknowledgments(result);

        Assert.Empty(aged);
        Assert.Empty(orphaned);
        Assert.Empty(dangling);
    }

    /// <summary>
    /// An acknowledgment within the window whose package is still untrusted is classified as dangling.
    /// </summary>
    [Fact]
    public void Classify_WithinWindowButUntrusted_IsDangling()
    {
        var result = CommandHelpersTests.Result(
            [CommandHelpersTests.Pkg("Polly", "7.2.4", TrustStatus.Untrusted, RecencyStatus.WithinWindowAccepted)],
            [CommandHelpersTests.Ack("Polly", "7.2.4")]);

        var (aged, orphaned, dangling) = CommandHelpers.ClassifyAcknowledgments(result);

        Assert.Empty(aged);
        Assert.Empty(orphaned);
        Assert.Single(dangling);
        Assert.Equal("Polly", dangling[0].Id);
    }

    /// <summary>
    /// A healthy acknowledgment (within window, trusted) appears in none of the three lists.
    /// </summary>
    [Fact]
    public void Classify_WithinWindowAndTrusted_IsHealthy()
    {
        var result = CommandHelpersTests.Result(
            [CommandHelpersTests.Pkg("Polly", "7.2.4", TrustStatus.TrustedPackage, RecencyStatus.WithinWindowAccepted)],
            [CommandHelpersTests.Ack("Polly", "7.2.4")]);

        var (aged, orphaned, dangling) = CommandHelpers.ClassifyAcknowledgments(result);

        Assert.Empty(aged);
        Assert.Empty(orphaned);
        Assert.Empty(dangling);
    }

    #endregion
}
