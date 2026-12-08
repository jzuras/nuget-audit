using NugetAudit.Core.Models;

namespace NugetAudit.Core.Trust;

/// <summary>
/// Evaluates the recency gate for a package: whether its publication date falls within the configured
/// recency window and, if so, whether the specific version has been accepted via a <c>trustedRecent</c>
/// entry in TrustConfig.json. Pure and deterministic — the caller supplies the reference time so results
/// do not depend on the wall clock (and tests can force a window with a large threshold).
/// </summary>
public static class RecencyEvaluator
{
    /// <summary>
    /// Determines the <see cref="RecencyStatus"/> for a single package version.
    /// </summary>
    /// <param name="published">The package version's publication date, or null when unknown.</param>
    /// <param name="recentDaysThreshold">The recency window in days; versions published within this many days gate the audit.</param>
    /// <param name="nowUtc">The reference time used to measure the package's age (supplied by the caller for determinism).</param>
    /// <param name="trustedRecent">The recency acknowledgments loaded from TrustConfig.json.</param>
    /// <param name="packageId">The package identifier being evaluated (matched case-insensitively against acknowledgments).</param>
    /// <param name="version">The resolved package version being evaluated (matched exactly against acknowledgments).</param>
    /// <returns>
    /// <see cref="RecencyStatus.NotApplicable"/> when the publication date is unknown or outside the window;
    /// <see cref="RecencyStatus.WithinWindowAccepted"/> when within the window and acknowledged;
    /// <see cref="RecencyStatus.WithinWindowUnaccepted"/> when within the window and not acknowledged.
    /// </returns>
    public static RecencyStatus Evaluate(
        DateTimeOffset? published,
        int recentDaysThreshold,
        DateTimeOffset nowUtc,
        IReadOnlyList<TrustedRecentEntry> trustedRecent,
        string packageId,
        string version)
    {
        ArgumentNullException.ThrowIfNull(trustedRecent);

        if (published is null)
        {
            return RecencyStatus.NotApplicable;
        }

        // Integer-day truncation mirrors the "Recently published" section rendering
        // (AuditCommand.RenderRecentlyPublished / PreviewOutputHelpers) so the gate and the
        // displayed window stay in lockstep.
        // A future-dated publish (clock skew, or a bad/corrupt registration timestamp) yields a
        // negative/zero day count, which is <= the threshold and so is treated as within the window
        // -- intentional: a package claiming to be published in the future is suspicious and should
        // gate until reviewed, not pass.
        int days = (int)(nowUtc - published.Value).TotalDays;

        if (days > recentDaysThreshold)
        {
            return RecencyStatus.NotApplicable;
        }

        bool accepted = trustedRecent.Any(e =>
            string.Equals(e.Id, packageId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(e.Version, version, StringComparison.Ordinal));

        return accepted is true
            ? RecencyStatus.WithinWindowAccepted
            : RecencyStatus.WithinWindowUnaccepted;
    }
}
