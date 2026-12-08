using NugetAudit.Core.Models;

namespace NugetAudit.Core.Services;

/// <summary>
/// Orchestrates a full NuGet package audit: dependency enumeration, metadata fetching, trust evaluation, and security checks.
/// </summary>
public interface IAuditRunner
{
    /// <summary>
    /// Runs a full NuGet audit for the specified path and options.
    /// </summary>
    /// <param name="options">Audit configuration including path, filter mode, and trust config location.</param>
    /// <param name="progress">
    /// Optional progress callback invoked with status messages during the audit.
    /// Callers in Blazor components must wrap this with <c>await InvokeAsync(StateHasChanged)</c>.
    /// </param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The complete audit result.</returns>
    Task<AuditResult> RunAuditAsync(
        AuditOptions options,
        Func<string, Task>? progress,
        CancellationToken ct);

    /// <summary>
    /// Evaluates the trust status of a single package version against the supplied configuration,
    /// fetching registration and search metadata from nuget.org. Used by <c>trust-recent</c> to decide
    /// whether accepting a recent version also requires adding a durable trusted-package entry.
    /// Does not scan for executable content.
    /// <para>
    /// NOTE: the returned <see cref="PackageInfo.RecencyStatus"/> is NOT populated by this method
    /// (it is always <see cref="RecencyStatus.NotApplicable"/>). Recency is a full-audit concern; a
    /// caller that needs it must evaluate <see cref="Trust.RecencyEvaluator"/> itself against the
    /// returned <see cref="PackageInfo.Published"/>.
    /// </para>
    /// </summary>
    /// <param name="packageId">The NuGet package identifier.</param>
    /// <param name="version">The concrete version string.</param>
    /// <param name="trustConfig">The trust configuration to evaluate against.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A fully evaluated <see cref="PackageInfo"/> for the package (trust status, publication date, etc.).</returns>
    Task<PackageInfo> EvaluateSingleAsync(
        string packageId,
        string version,
        TrustConfig trustConfig,
        CancellationToken ct);
}
