using NugetAudit.Core.Models;
using NugetAudit.Core.Trust;

namespace NugetAudit.Core.Tests;

/// <summary>
/// Unit tests for <see cref="RecencyEvaluator"/> — the pure recency-gate helper.
/// </summary>
public sealed class RecencyEvaluatorTests
{
    #region Properties

    /// <summary>Gets a fixed reference time used so the tests never depend on the wall clock.</summary>
    private static DateTimeOffset Now { get; } = new(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);

    #endregion

    #region Window boundary

    /// <summary>
    /// A package with no publication date is never gated by recency.
    /// </summary>
    [Fact]
    public void Evaluate_NullPublished_ReturnsNotApplicable()
    {
        RecencyStatus status = RecencyEvaluator.Evaluate(
            published: null,
            recentDaysThreshold: 14,
            nowUtc: RecencyEvaluatorTests.Now,
            trustedRecent: [],
            packageId: "Pkg",
            version: "1.0.0");

        Assert.Equal(RecencyStatus.NotApplicable, status);
    }

    /// <summary>
    /// A package published more days ago than the threshold is outside the window.
    /// </summary>
    [Fact]
    public void Evaluate_OlderThanThreshold_ReturnsNotApplicable()
    {
        RecencyStatus status = RecencyEvaluator.Evaluate(
            published: RecencyEvaluatorTests.Now.AddDays(-20),
            recentDaysThreshold: 14,
            nowUtc: RecencyEvaluatorTests.Now,
            trustedRecent: [],
            packageId: "Pkg",
            version: "1.0.0");

        Assert.Equal(RecencyStatus.NotApplicable, status);
    }

    /// <summary>
    /// A package published exactly at the threshold boundary is still within the window
    /// (integer-day truncation, matching the rendered "Recently published" section).
    /// </summary>
    [Fact]
    public void Evaluate_ExactlyAtThreshold_IsWithinWindow()
    {
        RecencyStatus status = RecencyEvaluator.Evaluate(
            published: RecencyEvaluatorTests.Now.AddDays(-14),
            recentDaysThreshold: 14,
            nowUtc: RecencyEvaluatorTests.Now,
            trustedRecent: [],
            packageId: "Pkg",
            version: "1.0.0");

        Assert.Equal(RecencyStatus.WithinWindowUnaccepted, status);
    }

    #endregion

    #region Acceptance matching

    /// <summary>
    /// A within-window package with no matching acknowledgment fails the gate.
    /// </summary>
    [Fact]
    public void Evaluate_WithinWindow_NoAck_ReturnsUnaccepted()
    {
        RecencyStatus status = RecencyEvaluator.Evaluate(
            published: RecencyEvaluatorTests.Now.AddDays(-3),
            recentDaysThreshold: 14,
            nowUtc: RecencyEvaluatorTests.Now,
            trustedRecent: [new TrustedRecentEntry("OtherPkg", "1.0.0", null, null)],
            packageId: "Pkg",
            version: "1.0.0");

        Assert.Equal(RecencyStatus.WithinWindowUnaccepted, status);
    }

    /// <summary>
    /// A within-window package whose id (case-insensitively) and version (exactly) match an
    /// acknowledgment passes the gate.
    /// </summary>
    [Fact]
    public void Evaluate_WithinWindow_MatchingAck_ReturnsAccepted()
    {
        RecencyStatus status = RecencyEvaluator.Evaluate(
            published: RecencyEvaluatorTests.Now.AddDays(-3),
            recentDaysThreshold: 14,
            nowUtc: RecencyEvaluatorTests.Now,
            trustedRecent: [new TrustedRecentEntry("pkg", "1.0.0", "2026-12-03", "reviewed")],
            packageId: "Pkg",
            version: "1.0.0");

        Assert.Equal(RecencyStatus.WithinWindowAccepted, status);
    }

    /// <summary>
    /// An acknowledgment for a different version does not accept the package — each version re-gates.
    /// </summary>
    [Fact]
    public void Evaluate_WithinWindow_VersionMismatch_ReturnsUnaccepted()
    {
        RecencyStatus status = RecencyEvaluator.Evaluate(
            published: RecencyEvaluatorTests.Now.AddDays(-3),
            recentDaysThreshold: 14,
            nowUtc: RecencyEvaluatorTests.Now,
            trustedRecent: [new TrustedRecentEntry("Pkg", "1.0.1", null, "reviewed")],
            packageId: "Pkg",
            version: "1.0.0");

        Assert.Equal(RecencyStatus.WithinWindowUnaccepted, status);
    }

    #endregion
}
