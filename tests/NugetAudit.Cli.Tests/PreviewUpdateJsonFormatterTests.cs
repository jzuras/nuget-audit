using System.Text.Json;
using NugetAudit.Cli.Output;
using NugetAudit.Core.Models;

namespace NugetAudit.Cli.Tests;

/// <summary>
/// Unit tests for <see cref="PreviewUpdateJsonFormatter"/>: verifies the structured JSON shape
/// (metadata fields plus the added / changed / removed sections).
/// </summary>
public class PreviewUpdateJsonFormatterTests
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
    /// Builds a preview-update result with one added, one changed, and one removed entry.
    /// </summary>
    private static PreviewUpdateResult BuildResult(bool isNewPackage) =>
        new(
            Added: [Package("Added.Pkg", "1.0.0")],
            Changed: [new PackageChangedEntry(Package("Changed.Pkg", "2.0.0"), OldVersion: "1.5.0")],
            Removed: ["Removed.Pkg"],
            ResolvedVersion: "9.9.9",
            VersionNote: null,
            IsNewPackage: isNewPackage,
            IsPartialResult: false,
            PartialResultReason: null);

    /// <summary>
    /// A new package resolves to action "Add".
    /// </summary>
    [Fact]
    public void Serialize_NewPackage_ActionIsAdd()
    {
        using var doc = JsonDocument.Parse(PreviewUpdateJsonFormatter.Serialize(BuildResult(isNewPackage: true)));

        Assert.Equal("Add", doc.RootElement.GetProperty("action").GetString());
        Assert.True(doc.RootElement.GetProperty("isNewPackage").GetBoolean());
        Assert.Equal("9.9.9", doc.RootElement.GetProperty("resolvedVersion").GetString());
    }

    /// <summary>
    /// An existing package resolves to action "Update".
    /// </summary>
    [Fact]
    public void Serialize_ExistingPackage_ActionIsUpdate()
    {
        using var doc = JsonDocument.Parse(PreviewUpdateJsonFormatter.Serialize(BuildResult(isNewPackage: false)));

        Assert.Equal("Update", doc.RootElement.GetProperty("action").GetString());
        Assert.False(doc.RootElement.GetProperty("isNewPackage").GetBoolean());
    }

    /// <summary>
    /// The three sections are emitted, and a changed entry carries both oldVersion and the package DTO.
    /// </summary>
    [Fact]
    public void Serialize_EmitsAddedChangedRemovedSections()
    {
        using var doc = JsonDocument.Parse(PreviewUpdateJsonFormatter.Serialize(BuildResult(isNewPackage: false)));
        var root = doc.RootElement;

        Assert.Equal("Added.Pkg", root.GetProperty("added")[0].GetProperty("packageId").GetString());

        var changed = root.GetProperty("changed")[0];
        Assert.Equal("1.5.0", changed.GetProperty("oldVersion").GetString());
        Assert.Equal("Changed.Pkg", changed.GetProperty("package").GetProperty("packageId").GetString());
        Assert.Equal("2.0.0", changed.GetProperty("package").GetProperty("version").GetString());

        Assert.Equal("Removed.Pkg", root.GetProperty("removed")[0].GetString());
    }
}
