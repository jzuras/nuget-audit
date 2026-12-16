using NugetAudit.Core.Models;

namespace NugetAudit.Core.Tests;

/// <summary>
/// Unit tests for <see cref="AuditResult.HasIssues"/>, focused on the recency-gate contribution.
/// </summary>
public sealed class AuditResultTests
{
    #region Helpers

    /// <summary>
    /// Builds a minimal <see cref="PackageInfo"/> with the given trust and recency status; all other
    /// fields are benign (trusted-looking, not deprecated, not vulnerable).
    /// </summary>
    /// <param name="trustStatus">The trust status to assign.</param>
    /// <param name="recencyStatus">The recency status to assign.</param>
    /// <returns>A package info instance for use in a result.</returns>
    private static PackageInfo MakePackage(
        TrustStatus trustStatus = TrustStatus.TrustedOwner,
        RecencyStatus recencyStatus = RecencyStatus.NotApplicable) =>
        new(
            PackageId: "Pkg",
            Version: "1.0.0",
            Authors: "author",
            Owners: ["owner"],
            Verified: true,
            TrustStatus: trustStatus,
            Description: null,
            ProjectUrl: null,
            LicenseExpression: null,
            LicenseUrl: null,
            Published: null,
            IsDeprecated: false,
            HasVulnerabilities: false,
            DependencyType: DependencyType.Direct,
            ExecutableContent: null,
            Projects: null,
            RecencyStatus: recencyStatus);

    /// <summary>
    /// Wraps the given packages in an otherwise-clean <see cref="AuditResult"/>.
    /// </summary>
    /// <param name="packages">The packages to include.</param>
    /// <returns>A result with clean setup state.</returns>
    private static AuditResult MakeResult(params PackageInfo[] packages) =>
        new(
            packages,
            PackageSourceMappingStatus.Configured,
            LockFileStatus.LockedAndEnforced,
            TotalProjects: 1,
            TrustedRecent: []);

    #endregion

    #region Tests

    /// <summary>
    /// A fully trusted, not-recent package produces no issues.
    /// </summary>
    [Fact]
    public void HasIssues_TrustedNotRecent_IsFalse()
    {
        AuditResult result = AuditResultTests.MakeResult(
            AuditResultTests.MakePackage(TrustStatus.TrustedOwner, RecencyStatus.NotApplicable));

        Assert.False(result.HasIssues);
    }

    /// <summary>
    /// A trusted package whose recent version has been accepted produces no issues.
    /// </summary>
    [Fact]
    public void HasIssues_TrustedRecentAccepted_IsFalse()
    {
        AuditResult result = AuditResultTests.MakeResult(
            AuditResultTests.MakePackage(TrustStatus.TrustedOwner, RecencyStatus.WithinWindowAccepted));

        Assert.False(result.HasIssues);
    }

    /// <summary>
    /// A trusted package within the recency window with no acknowledgment fails the gate —
    /// this is the core new behavior (recency fails even for trusted packages).
    /// </summary>
    [Fact]
    public void HasIssues_TrustedRecentUnaccepted_IsTrue()
    {
        AuditResult result = AuditResultTests.MakeResult(
            AuditResultTests.MakePackage(TrustStatus.TrustedOwner, RecencyStatus.WithinWindowUnaccepted));

        Assert.True(result.HasIssues);
    }

    #endregion
}
