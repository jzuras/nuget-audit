using NugetAudit.Cli.Output;
using NugetAudit.Core.Models;

namespace NugetAudit.Cli.Tests;

/// <summary>
/// Unit tests for <see cref="CsvFormatter"/>'s escaping: the formula/DDE injection guard
/// (CWE-1236) and the structural quoting, including their interaction.
/// </summary>
public class CsvFormatterTests
{
    #region Formula-injection guard

    /// <summary>
    /// A cell beginning with a formula trigger (=, +, -, @) is prefixed with a single quote.
    /// </summary>
    /// <param name="input">The raw value.</param>
    /// <param name="expected">The expected escaped value.</param>
    [Theory]
    [InlineData("=cmd()", "'=cmd()")]
    [InlineData("+1+2", "'+1+2")]
    [InlineData("-1+2", "'-1+2")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    public void CsvEscape_FormulaLeadingChar_IsPrefixedWithQuote(string input, string expected)
    {
        Assert.Equal(expected, CsvFormatter.CsvEscape(input));
    }

    /// <summary>
    /// A leading tab is a formula trigger and is prefixed with a single quote (no comma/quote/newline,
    /// so no structural quoting is applied).
    /// </summary>
    [Fact]
    public void CsvEscape_LeadingTab_IsPrefixedWithQuote()
    {
        Assert.Equal("'\tfoo", CsvFormatter.CsvEscape("\tfoo"));
    }

    /// <summary>
    /// A leading carriage return is a formula trigger (prefixed) and also a line break (structurally
    /// quoted), so both protections apply.
    /// </summary>
    [Fact]
    public void CsvEscape_LeadingCarriageReturn_IsPrefixedAndQuoted()
    {
        Assert.Equal("\"'\rfoo\"", CsvFormatter.CsvEscape("\rfoo"));
    }

    /// <summary>
    /// The Exec-column "scanned, none found" marker (<c>-</c>) is a formula trigger, so it is
    /// prefixed to <c>'-</c> in raw CSV (Excel hides the apostrophe; this pins the accepted behavior).
    /// </summary>
    [Fact]
    public void CsvEscape_ExecNoneMarker_IsPrefixed()
    {
        Assert.Equal("'-", CsvFormatter.CsvEscape("-"));
    }

    /// <summary>
    /// The Exec-column "not inspected" marker (<c>?</c>) is not a formula trigger and is unchanged.
    /// </summary>
    [Fact]
    public void CsvEscape_ExecNotInspectedMarker_IsUnchanged()
    {
        Assert.Equal("?", CsvFormatter.CsvEscape("?"));
    }

    #endregion

    #region No false positives

    /// <summary>
    /// Ordinary values (no delimiter, quote, line break, or leading formula character) are returned
    /// unchanged.
    /// </summary>
    /// <param name="input">A value that needs no escaping.</param>
    [Theory]
    [InlineData("Microsoft")]
    [InlineData("1.2.3")]
    [InlineData("2026-01-02T03:04:05Z")]
    [InlineData("MIT")]
    [InlineData("")]
    public void CsvEscape_SafeValue_IsUnchanged(string input)
    {
        Assert.Equal(input, CsvFormatter.CsvEscape(input));
    }

    #endregion

    #region Structural escaping

    /// <summary>
    /// A value containing a comma is quoted.
    /// </summary>
    [Fact]
    public void CsvEscape_Comma_IsQuoted()
    {
        Assert.Equal("\"a,b\"", CsvFormatter.CsvEscape("a,b"));
    }

    /// <summary>
    /// A formula trigger character in a non-leading position is NOT guard-prefixed (the guard checks
    /// only the first character); here only structural quoting applies, for the embedded comma.
    /// Pins the first-char-only semantics against a future "contains" vs "starts with" mistake.
    /// </summary>
    [Fact]
    public void CsvEscape_TriggerCharNotLeading_IsNotPrefixed()
    {
        Assert.Equal("\"a=b,c\"", CsvFormatter.CsvEscape("a=b,c"));
    }

    /// <summary>
    /// A bare carriage return mid-value (no LF) is quoted so it cannot split a row.
    /// </summary>
    [Fact]
    public void CsvEscape_BareCarriageReturnMidValue_IsQuoted()
    {
        Assert.Equal("\"a\rb\"", CsvFormatter.CsvEscape("a\rb"));
    }

    /// <summary>
    /// A full CRLF value is quoted exactly once (single wrapping, not double) -- the trigger set is
    /// a single OR-condition, not sequential passes.
    /// </summary>
    [Fact]
    public void CsvEscape_CrlfValue_IsQuotedOnce()
    {
        Assert.Equal("\"a\r\nb\"", CsvFormatter.CsvEscape("a\r\nb"));
    }

    /// <summary>
    /// A formula-leading value that also contains a comma gets both the quote prefix and structural
    /// quoting.
    /// </summary>
    [Fact]
    public void CsvEscape_FormulaLeadingAndComma_GetsBothProtections()
    {
        Assert.Equal("\"'=a,b\"", CsvFormatter.CsvEscape("=a,b"));
    }

    #endregion

    #region End-to-end row

    /// <summary>
    /// A malicious Authors / Owners value is neutralized when a full package row is formatted via
    /// <see cref="CsvFormatter.ToCsvLine"/> -- the injected cells are quote-prefixed in the output.
    /// </summary>
    [Fact]
    public void ToCsvLine_MaliciousMetadata_IsNeutralized()
    {
        var pkg = new PackageInfo(
            PackageId: "Evil.Pkg",
            Version: "1.0.0",
            Authors: "=HYPERLINK(\"http://evil\")",
            Owners: ["@cmd"],
            Verified: true,
            TrustStatus: TrustStatus.Untrusted,
            Description: null,
            ProjectUrl: null,
            LicenseExpression: null,
            LicenseUrl: null,
            Published: null,
            IsDeprecated: false,
            HasVulnerabilities: false,
            DependencyType: DependencyType.Direct,
            ExecutableContent: null);

        string line = CsvFormatter.ToCsvLine(pkg);

        // Authors cell contains a comma (the HYPERLINK argument) so it is quoted with the quote
        // prefix inside; the Owners cell starts with @ so it is quote-prefixed.
        Assert.Contains("\"'=HYPERLINK(", line, StringComparison.Ordinal);
        Assert.Contains("'@cmd", line, StringComparison.Ordinal);
    }

    #endregion
}
