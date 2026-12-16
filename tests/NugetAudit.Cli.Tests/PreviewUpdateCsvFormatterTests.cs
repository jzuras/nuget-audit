using NugetAudit.Cli.Output;
using NugetAudit.Core.Models;

namespace NugetAudit.Cli.Tests;

/// <summary>
/// Unit tests for <see cref="PreviewUpdateCsvFormatter"/>: verifies the flat CSV shape with the
/// leading ChangeType / OldVersion columns and the id-only Removed rows.
/// </summary>
public class PreviewUpdateCsvFormatterTests
{
    /// <summary>
    /// Builds a minimal <see cref="PackageInfo"/> for serialization tests.
    /// </summary>
    private static PackageInfo Package(
        string id,
        string version,
        TrustStatus trust = TrustStatus.TrustedOwner,
        DependencyType dependencyType = DependencyType.Direct) =>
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
            DependencyType: dependencyType,
            ExecutableContent: null);

    /// <summary>
    /// Builds a preview-update result with one added, one changed, and one removed entry.
    /// </summary>
    private static PreviewUpdateResult BuildResult() =>
        new(
            Added: [Package("Added.Pkg", "1.0.0")],
            Changed: [new PackageChangedEntry(Package("Changed.Pkg", "2.0.0"), OldVersion: "1.5.0")],
            Removed: ["Removed.Pkg"],
            ResolvedVersion: "9.9.9",
            VersionNote: null,
            IsNewPackage: false,
            IsPartialResult: false,
            PartialResultReason: null);

    /// <summary>
    /// Splits the serialized CSV into non-empty lines.
    /// </summary>
    private static string[] Lines(PreviewUpdateResult result) =>
        PreviewUpdateCsvFormatter.Serialize(result)
            .Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// The header prepends ChangeType and OldVersion to the shared audit columns.
    /// </summary>
    [Fact]
    public void Serialize_HeaderPrependsChangeTypeAndOldVersion()
    {
        string header = Lines(BuildResult())[0];

        Assert.StartsWith("ChangeType,OldVersion,DependencyType,PackageId,Version,", header, StringComparison.Ordinal);
    }

    /// <summary>
    /// The Added row uses ChangeType "Added" with an empty OldVersion.
    /// </summary>
    [Fact]
    public void Serialize_AddedRow_HasEmptyOldVersion()
    {
        string addedRow = Array.Find(Lines(BuildResult()), l => l.StartsWith("Added,", StringComparison.Ordinal))!;

        Assert.StartsWith("Added,,Direct,Added.Pkg,1.0.0,", addedRow, StringComparison.Ordinal);
    }

    /// <summary>
    /// The Changed row carries the old version in the OldVersion column and the new version in the
    /// package Version column.
    /// </summary>
    [Fact]
    public void Serialize_ChangedRow_CarriesOldVersion()
    {
        string changedRow = Array.Find(Lines(BuildResult()), l => l.StartsWith("Changed,", StringComparison.Ordinal))!;

        Assert.StartsWith("Changed,1.5.0,Direct,Changed.Pkg,2.0.0,", changedRow, StringComparison.Ordinal);
    }

    /// <summary>
    /// The Removed row carries only the ID in the PackageId column, with all other audit columns
    /// blank, and keeps the exact header column count.
    /// </summary>
    [Fact]
    public void Serialize_RemovedRow_IsIdOnlyAndColumnAligned()
    {
        var lines = Lines(BuildResult());
        int headerColumnCount = lines[0].Split(',').Length;
        string removedRow = Array.Find(lines, l => l.StartsWith("Removed,", StringComparison.Ordinal))!;

        string[] fields = removedRow.Split(',');

        Assert.Equal(headerColumnCount, fields.Length);
        Assert.Equal("Removed", fields[0]);
        Assert.Equal(string.Empty, fields[1]); // OldVersion
        Assert.Equal(string.Empty, fields[2]); // DependencyType
        Assert.Equal("Removed.Pkg", fields[3]); // PackageId
        Assert.Equal(string.Empty, fields[4]); // Version
    }

    /// <summary>
    /// Added rows are emitted in the same (TrustStatus, DependencyType, PackageId) order as the
    /// JSON formatter and the shared audit CSV — not by PackageId alone. The packages are built so
    /// that a PackageId-only sort would produce a different order, pinning the three-key sort.
    /// </summary>
    [Fact]
    public void Serialize_AddedRows_SortedByTrustThenDependencyThenId()
    {
        // Input is already PackageId-ascending (aaa, bbb, ccc, ddd). A correct three-key sort must
        // reorder it to: trusted+direct (ccc, ddd), then trusted+transitive (bbb), then untrusted (aaa).
        var result = new PreviewUpdateResult(
            Added:
            [
                Package("aaa-untrusted", "1.0.0", TrustStatus.Untrusted, DependencyType.Direct),
                Package("bbb-trusted-trans", "1.0.0", TrustStatus.TrustedOwner, DependencyType.Transitive),
                Package("ccc-trusted-dir", "1.0.0", TrustStatus.TrustedOwner, DependencyType.Direct),
                Package("ddd-trusted-dir", "1.0.0", TrustStatus.TrustedOwner, DependencyType.Direct),
            ],
            Changed: [],
            Removed: [],
            ResolvedVersion: "1.0.0",
            VersionNote: null,
            IsNewPackage: true,
            IsPartialResult: false,
            PartialResultReason: null);

        // PackageId is column index 3 (ChangeType, OldVersion, DependencyType, PackageId, ...).
        string[] addedIds = Lines(result)
            .Where(l => l.StartsWith("Added,", StringComparison.Ordinal))
            .Select(l => l.Split(',')[3])
            .ToArray();

        Assert.Equal(
            ["ccc-trusted-dir", "ddd-trusted-dir", "bbb-trusted-trans", "aaa-untrusted"],
            addedIds);
    }
}
