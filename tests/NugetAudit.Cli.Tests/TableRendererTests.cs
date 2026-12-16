using NugetAudit.Cli.Output;

namespace NugetAudit.Cli.Tests;

/// <summary>
/// Unit tests for <see cref="TableRenderer"/> display helpers, focused on the Owners column
/// headline selection (promoting the trusted owner over an arbitrary first co-owner).
/// </summary>
public class TableRendererTests
{
    /// <summary>
    /// When a trusted owner is supplied, it becomes the headline even if it is not the first owner
    /// returned by nuget.org (the Microsoft.* co-owner case, e.g. [AppInsightsSdk, Microsoft]).
    /// </summary>
    [Fact]
    public void FormatOwners_TrustedOwnerNotFirst_PromotesTrustedOwner()
    {
        string result = TableRenderer.FormatOwners(["AppInsightsSdk", "Microsoft"], "Microsoft");

        Assert.Equal("Microsoft +1", result);
    }

    /// <summary>
    /// With no trusted owner, the first owner remains the headline (unchanged legacy behavior).
    /// </summary>
    [Fact]
    public void FormatOwners_NoTrustedOwner_UsesFirstOwner()
    {
        string result = TableRenderer.FormatOwners(["Foo", "Bar"], trustedOwner: null);

        Assert.Equal("Foo +1", result);
    }

    /// <summary>
    /// A single trusted owner renders without a "+N" suffix.
    /// </summary>
    [Fact]
    public void FormatOwners_SingleTrustedOwner_NoSuffix()
    {
        string result = TableRenderer.FormatOwners(["Microsoft"], "Microsoft");

        Assert.Equal("Microsoft", result);
    }

    /// <summary>
    /// A trusted owner that is not actually present in the owners array is ignored; the headline
    /// falls back to the first owner.
    /// </summary>
    [Fact]
    public void FormatOwners_TrustedOwnerNotInArray_FallsBackToFirst()
    {
        string result = TableRenderer.FormatOwners(["Foo", "Bar"], "Microsoft");

        Assert.Equal("Foo +1", result);
    }

    /// <summary>
    /// An empty owners array renders as an empty string.
    /// </summary>
    [Fact]
    public void FormatOwners_EmptyOwners_ReturnsEmpty()
    {
        string result = TableRenderer.FormatOwners([], trustedOwner: null);

        Assert.Equal(string.Empty, result);
    }

    /// <summary>
    /// A trusted owner in a middle position of 3+ owners is promoted, and the "+N" count still
    /// reflects all other owners (length - 1), unaffected by which one is the headline.
    /// </summary>
    [Fact]
    public void FormatOwners_TrustedOwnerInMiddle_PromotesAndCountsAllOthers()
    {
        string result = TableRenderer.FormatOwners(["first", "Microsoft", "last"], "Microsoft");

        Assert.Equal("Microsoft +2", result);
    }

    /// <summary>
    /// Duplicate owner names do not break the count: "+N" is always owners.Length - 1.
    /// </summary>
    [Fact]
    public void FormatOwners_DuplicateOwners_CountIsLengthMinusOne()
    {
        string result = TableRenderer.FormatOwners(["x", "Microsoft", "Microsoft"], "Microsoft");

        Assert.Equal("Microsoft +2", result);
    }
}
