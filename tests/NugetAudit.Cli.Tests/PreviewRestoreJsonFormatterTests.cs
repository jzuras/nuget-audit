using System.Text.Json;
using NugetAudit.Cli.Output;
using NugetAudit.Core.Models;

namespace NugetAudit.Cli.Tests;

/// <summary>
/// Unit tests for <see cref="PreviewRestoreJsonFormatter"/>: verifies the structured JSON shape
/// (metadata fields plus the resolved package list rendered via the shared audit DTO).
/// </summary>
public class PreviewRestoreJsonFormatterTests
{
    /// <summary>
    /// Builds a minimal <see cref="PackageInfo"/> for serialization tests.
    /// </summary>
    private static PackageInfo Package(string id, string version, TrustStatus trust = TrustStatus.TrustedOwner) =>
        new(
            PackageId: id,
            Version: version,
            Authors: "Acme",
            Owners: ["acme"],
            Verified: true,
            TrustStatus: trust,
            Description: null,
            ProjectUrl: null,
            LicenseExpression: "MIT",
            LicenseUrl: null,
            Published: new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
            IsDeprecated: false,
            HasVulnerabilities: false,
            DependencyType: DependencyType.Direct,
            ExecutableContent: null);

    /// <summary>
    /// Top-level metadata fields are emitted with the result's values.
    /// </summary>
    [Fact]
    public void Serialize_EmitsMetadataFields()
    {
        var result = new PreviewRestoreResult(
            Added: [Package("Foo", "1.0.0")],
            DirectRefs: [new PackageRef("Foo", "1.0.0", "/proj/A.csproj")],
            IsApproximate: true,
            PrivateFeedCount: 2,
            NeedsReviewCount: 3,
            HasTrustConfig: true,
            RecentDaysThreshold: 21,
            ParseWarnings: null);

        using var doc = JsonDocument.Parse(PreviewRestoreJsonFormatter.Serialize(result));
        var root = doc.RootElement;

        Assert.True(root.GetProperty("isApproximate").GetBoolean());
        Assert.True(root.GetProperty("hasTrustConfig").GetBoolean());
        Assert.Equal(21, root.GetProperty("recentDaysThreshold").GetInt32());
        Assert.Equal(2, root.GetProperty("privateFeedCount").GetInt32());
        Assert.Equal(3, root.GetProperty("needsReviewCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("parseWarnings").ValueKind);
    }

    /// <summary>
    /// The added package list and directRefs are projected into the JSON.
    /// </summary>
    [Fact]
    public void Serialize_EmitsAddedPackagesAndDirectRefs()
    {
        var result = new PreviewRestoreResult(
            Added: [Package("Foo", "1.0.0")],
            DirectRefs: [new PackageRef("Foo", "1.0.0", "/proj/A.csproj")],
            IsApproximate: false,
            PrivateFeedCount: 0,
            NeedsReviewCount: 0);

        using var doc = JsonDocument.Parse(PreviewRestoreJsonFormatter.Serialize(result));
        var root = doc.RootElement;

        var added = root.GetProperty("added");
        Assert.Equal(1, added.GetArrayLength());
        Assert.Equal("Foo", added[0].GetProperty("packageId").GetString());
        Assert.Equal("TrustedOwner", added[0].GetProperty("trustStatus").GetString());

        var directRefs = root.GetProperty("directRefs");
        Assert.Equal(1, directRefs.GetArrayLength());
        Assert.Equal("Foo", directRefs[0].GetProperty("id").GetString());
        Assert.Equal("/proj/A.csproj", directRefs[0].GetProperty("projectFile").GetString());
    }

    /// <summary>
    /// Parse warnings are emitted as a JSON array when present.
    /// </summary>
    [Fact]
    public void Serialize_EmitsParseWarningsArray()
    {
        var result = new PreviewRestoreResult(
            Added: [],
            DirectRefs: [],
            IsApproximate: false,
            PrivateFeedCount: 0,
            NeedsReviewCount: 0,
            ParseWarnings: ["bad.csproj could not be parsed"]);

        using var doc = JsonDocument.Parse(PreviewRestoreJsonFormatter.Serialize(result));
        var warnings = doc.RootElement.GetProperty("parseWarnings");

        Assert.Equal(1, warnings.GetArrayLength());
        Assert.Equal("bad.csproj could not be parsed", warnings[0].GetString());
    }
}
