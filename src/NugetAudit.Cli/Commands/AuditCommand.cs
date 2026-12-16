using System.Globalization;
using NugetAudit.Cli.Output;
using NugetAudit.Core;
using NugetAudit.Core.Models;
using NugetAudit.Core.Services;
using Spectre.Console;
using System.CommandLine;

namespace NugetAudit.Cli.Commands;

/// <summary>
/// Builds and handles the <c>audit</c> subcommand: runs a NuGet package security audit
/// and renders results as a table, CSV, JSON, or package list.
/// </summary>
internal static class AuditCommand
{
    #region Trust Status Sets

    /// <summary>
    /// Gets the maximum number of transitive packages shown per primary owner in the table
    /// before the remainder is collapsed into a suppressed-count note.
    /// Exec-content packages always appear and count toward this limit.
    /// </summary>
    private const int TransitivePerOwnerLimit = 2;

    #endregion

    /// <summary>
    /// Creates and returns the configured <c>audit</c> <see cref="Command"/>.
    /// </summary>
    /// <returns>A configured System.CommandLine <see cref="Command"/> for the audit subcommand.</returns>
    internal static Command Create()
    {
        var pathOption = new Option<string>("--path")
        {
            Description = "Path to the solution, project, or directory to audit.",
            DefaultValueFactory = _ => ".",
        };

        var allOption = new Option<bool>("--all")
        {
            Description = "Show all packages, not just those needing review.",
        };

        var packageListOption = new Option<bool>("--package-list")
        {
            Description = "Output as a grouped package list for copy-pasting into TrustConfig.json.",
        };

        var includeExistingOption = new Option<bool>("--include-existing")
        {
            Description = "Include existing trusted packages in the output (use with --package-list).",
        };

        var checkOption = new Option<bool>("--check")
        {
            Description = "Exit with code 1 if any packages need review, are deprecated, have vulnerabilities, or if security advisories are present (missing lock file, RestoreLockedMode, pre-build target, or Package Source Mapping).",
        };

        var formatOption = new Option<string>("--format")
        {
            Description = "Output format: table, csv, or json.",
            DefaultValueFactory = _ => "table",
        };

        var outputOption = new Option<string?>("--output")
        {
            Description = "Write output to the specified file. Requires --format csv or --format json.",
        };

        var trustConfigOption = new Option<string?>("--trust-config")
        {
            Description = "Path to TrustConfig.json, or a directory containing it. Defaults to the solution directory.",
        };

        var verboseOption = new Option<bool>("--verbose")
        {
            Description = "Show full output without condensing: all transitive packages, all recently-published entries.",
        };

        var msbuildOption = new Option<bool>("--msbuild")
        {
            Description = "Emit findings as MSBuild canonical error lines (naming the project(s) that pull each flagged package) so a pre-build gate surfaces them in the build error list. Implies --check. Exit codes match --check: 0 clean, 1 findings, 2 tool error. Intended for an Exec gate with IgnoreExitCode=true that gates its sentinel on the exit code.",
        };

        var command = new Command("audit", "Run a NuGet package security audit.")
        {
            pathOption,
            allOption,
            packageListOption,
            includeExistingOption,
            checkOption,
            formatOption,
            outputOption,
            trustConfigOption,
            verboseOption,
            msbuildOption,
        };

        command.SetAction(async (parseResult, ct) =>
        {
            string path = parseResult.GetValue(pathOption) ?? ".";
            bool showAll = parseResult.GetValue(allOption);
            bool packageList = parseResult.GetValue(packageListOption);
            bool includeExisting = parseResult.GetValue(includeExistingOption);
            bool check = parseResult.GetValue(checkOption);
            string format = parseResult.GetValue(formatOption) ?? "table";
            string? outputFile = parseResult.GetValue(outputOption);
            string? trustConfigPath = parseResult.GetValue(trustConfigOption);
            bool verbose = parseResult.GetValue(verboseOption);
            bool msbuild = parseResult.GetValue(msbuildOption);

            // --msbuild is a check-mode output variant; imply --check so passing it alone still
            // produces the canonical error lines (rather than being silently ignored).
            check = check || msbuild;

            if (CommandHelpers.HasQuotedTrailingBackslash(path) || CommandHelpers.HasQuotedTrailingBackslash(trustConfigPath))
            {
                CommandHelpers.RenderTrailingBackslashError();
                Environment.ExitCode = 2;
                return;
            }

            int exitCode = await RunAuditAsync(
                path, showAll, packageList, includeExisting, check, format, outputFile, trustConfigPath, verbose,
                msbuild, ct);

            Environment.ExitCode = exitCode;
        });

        return command;
    }

    #region Core Logic

    /// <summary>
    /// Runs the audit and renders output. Returns the process exit code.
    /// </summary>
    /// <param name="path">Path to audit.</param>
    /// <param name="showAll">Show all packages, not just those needing review.</param>
    /// <param name="packageList">Output in package list mode.</param>
    /// <param name="includeExisting">Include all packages in package list mode.</param>
    /// <param name="check">Exit with code 1 on issues.</param>
    /// <param name="format">Output format: table, csv, or json.</param>
    /// <param name="outputFile">Optional output file path.</param>
    /// <param name="trustConfigPath">Optional TrustConfig.json path.</param>
    /// <param name="verbose">Show full output without condensing any sections.</param>
    /// <param name="msbuild">With check mode, emit MSBuild canonical error lines instead of the human-readable summary.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>0 on success (or no issues), 1 on error or issues in --check mode.</returns>
    private static async Task<int> RunAuditAsync(
        string path,
        bool showAll,
        bool packageList,
        bool includeExisting,
        bool check,
        string format,
        string? outputFile,
        string? trustConfigPath,
        bool verbose,
        bool msbuild,
        CancellationToken ct)
    {
        // Validate --format / --output up front (shared with the preview commands). An unrecognized
        // format would otherwise fall through the render switch's default to the table renderer,
        // silently ignoring --output (data loss) and exiting 0.
        int? validationExit = CommandHelpers.ValidateFormatAndOutput(format, outputFile);
        if (validationExit is not null)
        {
            return validationExit.Value;
        }

        bool isTableFormat = string.Equals(format, "table", StringComparison.OrdinalIgnoreCase);

        // Build DI container.
        var services = new ServiceCollection();
        services.AddNugetAuditCoreServices();
        using var provider = services.BuildServiceProvider();
        var runner = provider.GetRequiredService<IAuditRunner>();

        var options = new AuditOptions(path, showAll, packageList, includeExisting, check, trustConfigPath);

        AuditResult result;
        int lastProgressLen = 0;

        // Suppress progress when stdout is redirected (CI pipelines, file output) or in --check mode.
        // \r line-overwriting does not work in redirected output, and --check is a CI-first flag.
        bool showProgress = Console.IsOutputRedirected is false && check is false;

        try
        {
            result = await runner.RunAuditAsync(
                options,
                msg =>
                {
                    if (showProgress is true)
                    {
                        string padded = msg.PadRight(lastProgressLen);
                        lastProgressLen = msg.Length;
                        Console.Write($"\r{padded}");
                    }

                    return Task.CompletedTask;
                },
                ct);
        }
        catch (System.Xml.XmlException)
        {
            CommandHelpers.ErrorConsole.MarkupLine("[red]Error: The solution or project file contains invalid XML and could not be parsed.[/]");
            return 2;
        }
        catch (System.Text.Json.JsonException)
        {
            CommandHelpers.ErrorConsole.MarkupLine("[red]Error: TrustConfig.json contains invalid JSON -- not a .sln or .csproj file.[/]");
            return 2;
        }
        catch (UnauthorizedAccessException)
        {
            CommandHelpers.ErrorConsole.MarkupLine("[red]Error: Access to the specified file was denied  -- check file permissions.[/]");
            return 2;
        }
        catch (IOException ex)
        {
            CommandHelpers.ErrorConsole.MarkupLine($"[red]Error: File error: {Markup.Escape(ex.Message)}[/]");
            return 2;
        }
        catch (Exception ex)
        {
            CommandHelpers.ErrorConsole.MarkupLine($"[red]Error: {Markup.Escape(ex.Message)}[/]");
            return 2;
        }

        // Clear the progress line before rendering output, then a blank line to separate it from
        // the output. Both are tied to showProgress: when stdout is redirected (file/pipe) or in
        // --check mode no progress is shown, so emitting neither keeps machine-readable output
        // (csv/json) free of a stray leading blank line.
        if (showProgress is true)
        {
            Console.Write($"\r{new string(' ', lastProgressLen)}\r");
            Console.WriteLine();
        }

        // --- Package List Mode ---
        if (packageList is true)
        {
            RenderPackageListOutput(result, includeExisting);
            return 0;
        }

        // All packages that need review (used for counts and as the base for CSV/JSON).
        PackageInfo[] allNeedsReview = showAll is true
            ? result.Packages
            : result.Packages.Where(p => CommandHelpers.NeedsReview.Contains(p.TrustStatus)).ToArray();

        // --- Check Mode ---
        if (check is true)
        {
            return msbuild is true
                ? RenderCheckMsbuildOutput(result)
                : RenderCheckOutput(result);
        }

        // --- Machine-readable output (csv/json) ---
        // Emit ONLY the payload so stdout stays valid for redirection/piping -- no filtering line,
        // summary, advisories, hints, or sponsor nudge (unlike table mode, which renders them all
        // below). Mirrors the preview commands' early-return. allNeedsReview is the same set csv/json
        // emits today (showAll ? all : needs-review); only the surrounding console noise is removed.
        if (isTableFormat is false)
        {
            try
            {
                RenderPackageOutput(allNeedsReview, format, outputFile);
            }
            catch (UnauthorizedAccessException ex)
            {
                CommandHelpers.ErrorConsole.MarkupLine($"[red]Error: Could not write output file -- {Markup.Escape(ex.Message)}[/]");
                return 2;
            }
            catch (IOException ex)
            {
                CommandHelpers.ErrorConsole.MarkupLine($"[red]Error: {Markup.Escape(ex.Message)}[/]");
                return 2;
            }

            return 0;
        }

        // For table format: apply per-owner transitive grouping unless --all or --verbose.
        // CSV/JSON always receives the full set (machine-readable output should be complete).
        bool applyGrouping = isTableFormat && showAll is false && verbose is false;

        PackageInfo[] tablePackages;
        int suppressedTransitiveCount = 0;
        PackageInfo[] renderedTransNeedsReview;

        if (applyGrouping is true)
        {
            var directNeedsReview = allNeedsReview
                .Where(p => p.DependencyType == DependencyType.Direct)
                .ToArray();

            var transitiveNeedsReview = allNeedsReview
                .Where(p => p.DependencyType == DependencyType.Transitive)
                .ToArray();

            var (groupedTrans, suppressed) = ApplyTransitiveGrouping(transitiveNeedsReview);
            suppressedTransitiveCount = suppressed;
            tablePackages = [.. directNeedsReview, .. groupedTrans];
            renderedTransNeedsReview = groupedTrans;
        }
        else
        {
            tablePackages = allNeedsReview;
            renderedTransNeedsReview = allNeedsReview
                .Where(p => p.DependencyType == DependencyType.Transitive)
                .ToArray();
        }

        // --- Normal Table/CSV/JSON Output ---
        if (showAll is false)
        {
            Console.WriteLine(
                $"Filtering to show only packages needing review... Found {allNeedsReview.Length} package(s) needing review.");
            Console.WriteLine();
        }

        if (tablePackages.Length > 0)
        {
            RenderPackageOutput(tablePackages, format, outputFile);

            if (suppressedTransitiveCount > 0)
            {
                AnsiConsole.MarkupLine(
                    $"[grey]{suppressedTransitiveCount} more transitive package(s) from owners already listed  -- use [bold]--verbose[/] for full list.[/]");
            }

            Console.WriteLine();
        }
        else
        {
            AnsiConsole.MarkupLine("[green]No packages match the current filter criteria.[/]");
        }

        // Summary and advisories always rendered in normal mode.
        RenderNoTrustConfigWarning(result);
        RenderProvenance(allNeedsReview);
        RenderSummary(result);
        RenderSecurityConcerns(result);
        RenderRecentlyPublished(result, verbose);
        RenderAcknowledgmentHealth(result, msbuild: false);
        RenderExecContentAlert(result);
        RenderActionRequired(result);
        RenderTransitiveNuGetWhy(renderedTransNeedsReview, path);
        RenderAdvisories(result);

        if (showAll is false)
        {
            AnsiConsole.MarkupLine("[grey]Run [bold]nuget-audit audit --all[/] to show all packages in the table.[/]");
        }

#if INCLUDE_UI
        AnsiConsole.MarkupLine("[grey]Run [bold]nuget-audit ui[/] to open the interactive browser UI.[/]");
        Console.WriteLine();
#endif

        RenderSponsorNudge();

        return 0;
    }

    /// <summary>
    /// Displays a sponsor message on 20% of interactive runs.
    /// Suppressed when stdout is redirected or NUGET_AUDIT_NO_SPONSOR is set.
    /// </summary>
    private static void RenderSponsorNudge()
    {
        if (Console.IsOutputRedirected is true)
        {
            return;
        }

        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NUGET_AUDIT_NO_SPONSOR")) is false)
        {
            return;
        }

#pragma warning disable CA5394 // Random is intentional  -- non-security use (sponsor prompt display probability)
        if (Random.Shared.NextDouble() >= 0.20)
#pragma warning restore CA5394
        {
            return;
        }

        Console.WriteLine();
        AnsiConsole.MarkupLine("[grey]nuget-audit is free. If it's useful, consider sponsoring: https://www.nuget.org/packages/nuget-audit  (set NUGET_AUDIT_NO_SPONSOR=1 to disable)[/]");
    }

    #endregion

    #region Transitive Grouping

    /// <summary>
    /// Applies per-owner grouping to transitive packages needing review.
    /// Up to <see cref="TransitivePerOwnerLimit"/> packages are shown per primary owner.
    /// Packages with executable content, deprecation, or vulnerabilities are always included
    /// and count toward the limit. Plain packages (none of these flags) fill remaining slots.
    /// </summary>
    /// <param name="transNeedsReview">All transitive packages needing review.</param>
    /// <returns>
    /// The filtered set to display, and the count of packages that were suppressed.
    /// </returns>
    private static (PackageInfo[] Filtered, int Suppressed) ApplyTransitiveGrouping(
        PackageInfo[] transNeedsReview)
    {
        var display = new List<PackageInfo>();
        int suppressed = 0;

        // Group by primary owner (first element of Owners array).
        var groups = transNeedsReview
            .GroupBy(p => p.Owners.Length > 0 ? p.Owners[0] : string.Empty,
                StringComparer.OrdinalIgnoreCase);

        foreach (var group in groups)
        {
            // Always show packages with exec content, deprecation, or vulnerabilities  --
            // each is independently actionable regardless of the per-owner limit.
            var alwaysShow = group
                .Where(p => p.ExecutableContent?.Length > 0 || p.IsDeprecated || p.HasVulnerabilities)
                .OrderBy(p => p.PackageId, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var plain = group
                .Where(p => p.ExecutableContent is null || p.ExecutableContent.Length == 0)
                .Where(p => p.IsDeprecated is false && p.HasVulnerabilities is false)
                .OrderBy(p => p.PackageId, StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var pkg in alwaysShow)
            {
                display.Add(pkg);
            }

            // Fill remaining slots up to the per-owner limit with plain packages.
            int remaining = Math.Max(0, TransitivePerOwnerLimit - alwaysShow.Count);

            foreach (var pkg in plain)
            {
                if (remaining > 0)
                {
                    display.Add(pkg);
                    remaining--;
                }
                else
                {
                    suppressed++;
                }
            }
        }

        return ([.. display], suppressed);
    }

    #endregion

    #region Output Sections

    /// <summary>
    /// Renders output in --check mode: summary counts plus terse per-package detail lists (packages
    /// needing trust review and recently-published packages needing acceptance, each naming the
    /// projects that pull them) and any security advisories -- but no full table.
    /// Exits with code 1 if any package issues are found or if any security advisories are present.
    /// Package issues include unaccepted recently-published packages (the recency gate). Security
    /// advisories cover setup gaps that undermine the zero-trust workflow: missing lock file, missing
    /// RestoreLockedMode, missing pre-build target, or missing PSM.
    /// </summary>
    /// <param name="result">The audit result.</param>
    /// <returns>0 if no issues or advisories, 1 if issues or advisories found.</returns>
    private static int RenderCheckOutput(AuditResult result)
    {
        int trustIssues = result.Packages
            .Count(p => CommandHelpers.NeedsReview.Contains(p.TrustStatus));
        int deprecated = result.Packages.Count(p => p.IsDeprecated);
        int vulnerable = result.Packages.Count(p => p.HasVulnerabilities);

        var recentUnaccepted = result.Packages
            .Where(p => p.RecencyStatus is RecencyStatus.WithinWindowUnaccepted)
            .OrderBy(p => p.PackageId, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        string trustColor = trustIssues > 0 ? "yellow" : "green";
        string deprColor = deprecated > 0 ? "red" : "green";
        string vulnColor = vulnerable > 0 ? "red" : "green";
        string recentColor = recentUnaccepted.Length > 0 ? "red" : "green";

        AnsiConsole.MarkupLine(
            $"[{trustColor}]Packages needing trust review:   {trustIssues}[/]");
        AnsiConsole.MarkupLine(
            $"[{deprColor}]Deprecated packages:             {deprecated}[/]");
        AnsiConsole.MarkupLine(
            $"[{vulnColor}]Packages with vulnerabilities:   {vulnerable}[/]");
        AnsiConsole.MarkupLine(
            $"[{recentColor}]Recently published (unaccepted): {recentUnaccepted.Length}[/]");

        // Name the project(s) that pull each package needing review. On a multi-project solution
        // MSBuild attributes a failed pre-build audit to an arbitrary project; this lists the
        // projects that actually contain the flagged package so the build failure is actionable.
        var needsReview = result.Packages
            .Where(p => CommandHelpers.NeedsReview.Contains(p.TrustStatus))
            .OrderBy(p => p.PackageId, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (needsReview.Length > 0)
        {
            Console.WriteLine();
            AnsiConsole.MarkupLine("[yellow]Needs review -- pulled in by:[/]");

            foreach (var pkg in needsReview)
            {
                string trustLabel = TableRenderer.FormatTrustStatus(pkg.TrustStatus);
                string projects = pkg.Projects is { Length: > 0 }
                    ? string.Join(", ", pkg.Projects)
                    : "(provenance unavailable)";

                AnsiConsole.MarkupLine(
                    $"[yellow]  {Markup.Escape(pkg.PackageId)} {Markup.Escape(pkg.Version)}  [[{Markup.Escape(trustLabel)}]]  -> {Markup.Escape(projects)}[/]");
            }
        }

        // Recently-published packages within the window that have not been accepted. These fail the
        // recency gate regardless of trust status; the user must review and explicitly accept them.
        if (recentUnaccepted.Length > 0)
        {
            Console.WriteLine();
            AnsiConsole.MarkupLine(
                $"[red]Within the recency window ({result.RecentDaysThreshold} days) -- needs acceptance -- pulled in by:[/]");

            foreach (var pkg in recentUnaccepted)
            {
                string projects = pkg.Projects is { Length: > 0 }
                    ? string.Join(", ", pkg.Projects)
                    : "(provenance unavailable)";

                AnsiConsole.MarkupLine(
                    $"[red]  {Markup.Escape(pkg.PackageId)} {Markup.Escape(pkg.Version)}  -> {Markup.Escape(projects)}[/]");
            }

            Console.WriteLine();
            AnsiConsole.MarkupLine(
                "[yellow]Review with [bold]nuget-audit preview-update <id> --version <ver>[/] (inspect targets/scripts),[/]");
            AnsiConsole.MarkupLine(
                "[yellow]  then accept with [bold]nuget-audit trust-recent <id> --version <ver> --note \"...\"[/]. If anything looks off, wait out the window.[/]");
        }

        RenderAcknowledgmentHealth(result, msbuild: false);

        // Advisory conditions  -- setup gaps that undermine the zero-trust workflow.
        bool hasLockAdvisory = result.LockFileStatus is not LockFileStatus.LockedAndEnforced;
        bool hasPsmAdvisory = result.PsmStatus is PackageSourceMappingStatus.NotConfigured;
        bool hasAdvisoryIssue = hasLockAdvisory || hasPsmAdvisory || result.HasNonPreventiveBuildTarget;

        if (hasAdvisoryIssue is true)
        {
            Console.WriteLine();
        }

        if (result.LockFileStatus is LockFileStatus.NoLockFile)
        {
            AnsiConsole.MarkupLine("[red]Security advisory: No packages.lock.json found  -- lock file enforcement is missing.[/]");
        }
        else if (result.LockFileStatus is LockFileStatus.LockFileNoEnforcement)
        {
            AnsiConsole.MarkupLine("[red]Security advisory: packages.lock.json found but RestoreLockedMode is not set.[/]");
        }
        else if (result.LockFileStatus is LockFileStatus.LockedEnforcedNoBuildTarget)
        {
            AnsiConsole.MarkupLine("[red]Security advisory: RestoreLockedMode=true is set but no Directory.Build.targets with a nuget-audit invocation was found.[/]");
        }

        if (hasPsmAdvisory is true)
        {
            AnsiConsole.MarkupLine("[red]Security advisory: Package Source Mapping is not configured  -- dependency confusion risk with multiple feeds.[/]");
        }

        if (result.HasNonPreventiveBuildTarget is true)
        {
            AnsiConsole.MarkupLine("[red]Security advisory: the Directory.Build.targets pre-build gate uses BeforeTargets=\"Build\" (runs after compilation). Re-run nuget-audit init --force-targets to regenerate the preventive gate.[/]");
        }

        if (result.HasIssues || hasAdvisoryIssue)
        {
            Console.WriteLine();
            AnsiConsole.MarkupLine("[yellow]Run [bold]nuget-audit audit[/] for full details.[/]");
            return 1;
        }

        return 0;
    }

    /// <summary>
    /// Renders check-mode findings as MSBuild canonical error lines (<c>origin : error CODE: text</c>)
    /// on stdout, one per flagged package, each naming the project(s) that pull it. When this output is
    /// produced by an <c>&lt;Exec&gt;</c> task in a pre-build gate, MSBuild promotes these lines to real
    /// build errors in the error list — so a multi-project failure names the project that actually
    /// contains the violation, not whichever project MSBuild happened to attribute the Exec to.
    /// Plain <see cref="Console.WriteLine(string)"/> is used (not Spectre markup) so each line matches
    /// MSBuild's canonical error regex exactly.
    /// </summary>
    /// <param name="result">The audit result.</param>
    /// <returns>1 if any package issues or setup advisories were emitted, 0 otherwise.</returns>
    private static int RenderCheckMsbuildOutput(AuditResult result)
    {
        // CA1303: this CLI emits non-localized English diagnostics. Canonical MSBuild error lines
        // must be written with Console.WriteLine rather than AnsiConsole, which reflows long lines
        // to the console width and would split a line mid-text, breaking the canonical error format.
#pragma warning disable CA1303
        var needsReview = result.Packages
            .Where(p => CommandHelpers.NeedsReview.Contains(p.TrustStatus))
            .OrderBy(p => p.PackageId, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        foreach (var pkg in needsReview)
        {
            Console.WriteLine(
                $"nuget-audit : error NA0001: '{pkg.PackageId}' {pkg.Version} {DescribeTrustConcern(pkg.TrustStatus)}; pulled in by: {FormatProjects(pkg)}");
        }

        foreach (var pkg in result.Packages
            .Where(p => p.IsDeprecated)
            .OrderBy(p => p.PackageId, StringComparer.OrdinalIgnoreCase))
        {
            Console.WriteLine(
                $"nuget-audit : error NA0002: '{pkg.PackageId}' {pkg.Version} is deprecated; pulled in by: {FormatProjects(pkg)}");
        }

        foreach (var pkg in result.Packages
            .Where(p => p.HasVulnerabilities)
            .OrderBy(p => p.PackageId, StringComparer.OrdinalIgnoreCase))
        {
            Console.WriteLine(
                $"nuget-audit : error NA0003: '{pkg.PackageId}' {pkg.Version} has known vulnerabilities; pulled in by: {FormatProjects(pkg)}");
        }

        foreach (var pkg in result.Packages
            .Where(p => p.RecencyStatus is RecencyStatus.WithinWindowUnaccepted)
            .OrderBy(p => p.PackageId, StringComparer.OrdinalIgnoreCase))
        {
            Console.WriteLine(
                $"nuget-audit : error NA0004: '{pkg.PackageId}' {pkg.Version} was published within the recency window ({result.RecentDaysThreshold} days) and has not been accepted; preview it, then run 'nuget-audit trust-recent {pkg.PackageId} --version {pkg.Version} --note \"...\"'; pulled in by: {FormatProjects(pkg)}");
        }

        RenderAcknowledgmentHealth(result, msbuild: true);

        bool hasLockAdvisory = result.LockFileStatus is not LockFileStatus.LockedAndEnforced;
        bool hasPsmAdvisory = result.PsmStatus is PackageSourceMappingStatus.NotConfigured;

        if (result.LockFileStatus is LockFileStatus.NoLockFile)
        {
            Console.WriteLine("nuget-audit : error NA0010: no packages.lock.json found; lock file enforcement is missing.");
        }
        else if (result.LockFileStatus is LockFileStatus.LockFileNoEnforcement)
        {
            Console.WriteLine("nuget-audit : error NA0010: packages.lock.json found but RestoreLockedMode is not set.");
        }
        else if (result.LockFileStatus is LockFileStatus.LockedEnforcedNoBuildTarget)
        {
            // NA0013 (a gate code), not NA0010 (lock): the lock file IS enforced here — what is missing
            // is the pre-build gate, so this is a gate-setup gap, not a lock-file gap. Keeping it under
            // NA0010 conflated "lock enforced" with "fully protected".
            Console.WriteLine("nuget-audit : error NA0013: RestoreLockedMode=true is set but no Directory.Build.targets pre-build gate invoking nuget-audit was found; run 'nuget-audit init' to create it.");
        }

        if (hasPsmAdvisory is true)
        {
            Console.WriteLine("nuget-audit : error NA0011: Package Source Mapping is not configured; dependency confusion risk with multiple feeds.");
        }

        if (result.HasNonPreventiveBuildTarget is true)
        {
            Console.WriteLine("nuget-audit : error NA0012: the Directory.Build.targets pre-build gate uses BeforeTargets=\"Build\" (runs after compilation); re-run 'nuget-audit init --force-targets' to regenerate the preventive gate.");
        }

        // Exit-code contract (shared with plain --check): 1 = findings present. A pre-build gate is
        // expected to run this under Exec with IgnoreExitCode="true" (so the generic MSB3073/MSB3077 is
        // suppressed and only the canonical NA lines above surface) and to gate its sentinel Touch on the
        // captured exit code — 0 touches, 1 does not. Tool errors return 2 (see RunAuditAsync / Program),
        // letting the gate distinguish "findings" from "could not run" and fail closed on the latter.
        return result.HasIssues || hasLockAdvisory || hasPsmAdvisory || result.HasNonPreventiveBuildTarget ? 1 : 0;
#pragma warning restore CA1303
    }

    /// <summary>
    /// Produces a human-readable description of why a package needs trust review, for use in the
    /// standalone MSBuild error lines (where the terse table label such as "!VerChg!" would be cryptic).
    /// </summary>
    /// <param name="status">The package trust status.</param>
    /// <returns>A plain-language description of the trust concern.</returns>
    private static string DescribeTrustConcern(TrustStatus status)
    {
        return status switch
        {
            TrustStatus.Untrusted => "is untrusted: no nuget.org prefix reservation and not in trustedPackages",
            TrustStatus.VersionChanged => "changed version since it was last trusted; re-review required",
            TrustStatus.VerifiedUnknownOwner => "has a verified prefix but an owner not in your trusted owners",
            _ => "needs trust review",
        };
    }

    /// <summary>
    /// Formats a package's project provenance as a comma-separated list, or a placeholder when
    /// no provenance was captured.
    /// </summary>
    /// <param name="pkg">The package.</param>
    /// <returns>The comma-separated project names, or "unknown project(s)".</returns>
    private static string FormatProjects(PackageInfo pkg)
    {
        return pkg.Projects is { Length: > 0 }
            ? string.Join(", ", pkg.Projects)
            : "unknown project(s)";
    }

    /// <summary>
    /// Renders package list output (--package-list mode).
    /// </summary>
    /// <param name="result">The audit result.</param>
    /// <param name="includeExisting">When true, shows all packages grouped by status.</param>
    private static void RenderPackageListOutput(AuditResult result, bool includeExisting)
    {
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[cyan bold]=================================================================[/]");
        AnsiConsole.MarkupLine("[cyan bold]  Package List Mode[/]");
        AnsiConsole.MarkupLine("[cyan bold]=================================================================[/]");
        AnsiConsole.WriteLine();

        if (includeExisting is true)
        {
            PackageListFormatter.RenderAll(result.Packages);
        }
        else
        {
            PackageListFormatter.RenderNeedsReview(result.Packages);
        }

        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[cyan]Location: Edit TrustConfig.json at the solution root.[/]");
        AnsiConsole.MarkupLine("[cyan]After updating the list, run the audit normally to identify packages needing review.[/]");
        AnsiConsole.WriteLine();
    }

    /// <summary>
    /// Renders the package table, CSV, or JSON output.
    /// </summary>
    /// <param name="packages">The filtered packages to display.</param>
    /// <param name="format">Output format: table, csv, or json.</param>
    /// <param name="outputFile">Optional file path for output.</param>
    private static void RenderPackageOutput(PackageInfo[] packages, string format, string? outputFile)
    {
        switch (format.ToLowerInvariant())
        {
            case "csv":
                CsvFormatter.Write(packages, outputFile);
                break;

            case "json":
                JsonFormatter.Write(packages, outputFile);
                break;

            case "table":
                TableRenderer.Render(packages);
                break;

            default:
                TableRenderer.Render(packages);
                break;
        }
    }

    /// <summary>
    /// Renders a warning when no TrustConfig.json was found, prompting the user to run init.
    /// </summary>
    /// <param name="result">The audit result.</param>
    private static void RenderNoTrustConfigWarning(AuditResult result)
    {
        if (result.HasTrustConfig is true)
        {
            return;
        }

        AnsiConsole.MarkupLine("[yellow bold]WARNING: No TrustConfig.json found.[/]");
        AnsiConsole.MarkupLine(
            "[yellow]  All packages are evaluated with no trusted owners or trusted packages.[/]");
        AnsiConsole.MarkupLine(
            "[yellow]  Run [bold]nuget-audit init[/] to create a TrustConfig.json, then edit it to add your trusted owners.[/]");
        Console.WriteLine();
    }

    /// <summary>
    /// Renders which project(s) pull each package needing review (multi-project provenance).
    /// On a multi-project solution this attributes each finding to the projects that actually
    /// contain it, independent of which project a build gate happens to fail against.
    /// Silent when no needs-review package carries captured provenance.
    /// </summary>
    /// <param name="needsReview">The packages needing review.</param>
    private static void RenderProvenance(PackageInfo[] needsReview)
    {
        var withProjects = needsReview
            .Where(p => p.Projects is { Length: > 0 })
            .OrderBy(p => p.PackageId, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (withProjects.Length == 0)
        {
            return;
        }

        AnsiConsole.MarkupLine("[white]Pulled in by (project provenance):[/]");

        foreach (var pkg in withProjects)
        {
            string projects = string.Join(", ", pkg.Projects!);
            AnsiConsole.MarkupLine(
                $"[grey]  {Markup.Escape(pkg.PackageId)} {Markup.Escape(pkg.Version)}  -> {Markup.Escape(projects)}[/]");
        }

        Console.WriteLine();
    }

    /// <summary>
    /// Renders the summary section: total counts, breakdown by trust status.
    /// </summary>
    /// <param name="result">The audit result.</param>
    private static void RenderSummary(AuditResult result)
    {
        var pkgs = result.Packages;

        int direct = pkgs.Count(p => p.DependencyType == DependencyType.Direct);
        int transitive = pkgs.Count(p => p.DependencyType == DependencyType.Transitive);
        int trustedOwnerCount = pkgs.Count(p => p.TrustStatus == TrustStatus.TrustedOwner);
        int privateFeed = pkgs.Count(p => p.TrustStatus == TrustStatus.PrivateFeed);
        int trusted = pkgs.Count(p => p.TrustStatus == TrustStatus.TrustedPackage);
        int unknownOwner = pkgs.Count(p => p.TrustStatus == TrustStatus.VerifiedUnknownOwner);
        int versionChanged = pkgs.Count(p => p.TrustStatus == TrustStatus.VersionChanged);
        int untrusted = pkgs.Count(p => p.TrustStatus == TrustStatus.Untrusted);

        AnsiConsole.MarkupLine("[cyan bold]=== Summary ===[/]");
        AnsiConsole.MarkupLine($"[white]Total packages: {pkgs.Length}  (projects: {result.TotalProjects})[/]");
        AnsiConsole.MarkupLine($"[white]  Direct dependencies:     {direct}[/]");
        AnsiConsole.MarkupLine($"[white]  Transitive dependencies: {transitive}[/]");
        Console.WriteLine();

        AnsiConsole.MarkupLine("[white]Packages by trust status:[/]");
        AnsiConsole.MarkupLine($"[green]  TrustedOwner (prefix reserved + trusted):  {trustedOwnerCount}[/]");
        AnsiConsole.MarkupLine($"[cyan]  Private feeds (not on nuget.org):          {privateFeed}[/]");

        if (trusted > 0)
        {
            AnsiConsole.MarkupLine($"[green]  Manually approved (trustedPackages list):  {trusted}[/]");
        }

        if (unknownOwner > 0)
        {
            AnsiConsole.MarkupLine($"[yellow]  Verified but untrusted owner:              {unknownOwner}[/]");
        }

        if (versionChanged > 0)
        {
            AnsiConsole.MarkupLine($"[red]  Version changed - re-review required:      {versionChanged}[/]");
        }

        if (untrusted > 0)
        {
            AnsiConsole.MarkupLine($"[yellow]  Untrusted (no prefix reservation):         {untrusted}[/]");
        }
        Console.WriteLine();
    }

    /// <summary>
    /// Renders the security concerns section: deprecated and vulnerable packages.
    /// </summary>
    /// <param name="result">The audit result.</param>
    private static void RenderSecurityConcerns(AuditResult result)
    {
        var deprecated = result.Packages.Where(p => p.IsDeprecated).ToArray();
        var vulnerable = result.Packages.Where(p => p.HasVulnerabilities).ToArray();

        AnsiConsole.MarkupLine("[white]Security concerns:[/]");

        string deprColor = deprecated.Length > 0 ? "red" : "white";
        AnsiConsole.MarkupLine($"[{deprColor}]  Deprecated packages:           {deprecated.Length}[/]");

        foreach (var pkg in deprecated)
        {
            AnsiConsole.MarkupLine($"[red]    - {Markup.Escape(pkg.PackageId)} {Markup.Escape(pkg.Version)}[/]");
        }

        string vulnColor = vulnerable.Length > 0 ? "red" : "white";
        AnsiConsole.MarkupLine($"[{vulnColor}]  Packages with vulnerabilities: {vulnerable.Length}[/]");

        foreach (var pkg in vulnerable)
        {
            AnsiConsole.MarkupLine($"[red]    - {Markup.Escape(pkg.PackageId)} {Markup.Escape(pkg.Version)}[/]");
        }

        Console.WriteLine();

        // dotnet nuget why for security-concern transitives.
        var securityTransitive = deprecated
            .Concat(vulnerable)
            .Where(p => p.DependencyType == DependencyType.Transitive)
            .GroupBy(p => p.PackageId, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(p => p.PackageId, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (securityTransitive.Length > 0)
        {
            AnsiConsole.MarkupLine(
                "[red]Use 'dotnet nuget why' to trace which package brings in these security concerns:[/]");

            foreach (var pkg in securityTransitive)
            {
                AnsiConsole.MarkupLine(
                    $"[cyan]  dotnet nuget why {Markup.Escape(pkg.PackageId)}[/]");
            }

            Console.WriteLine();
        }
    }

    /// <summary>
    /// Renders the recently-published packages section.
    /// Unaccepted packages (within the window, no trustedRecent entry) are always shown individually --
    /// they fail the recency gate until accepted. Accepted packages are collapsed to a single count line
    /// unless <paramref name="verbose"/> is true.
    /// </summary>
    /// <param name="result">The audit result.</param>
    /// <param name="verbose">When true, all entries are shown without condensing.</param>
    private static void RenderRecentlyPublished(AuditResult result, bool verbose)
    {
        int threshold = result.RecentDaysThreshold;

        // Membership is derived from the gate's own RecencyStatus (computed once during the audit),
        // NOT from a re-computed render-time date filter -- otherwise a package sitting on the day
        // boundary could be gated (via RecencyStatus) yet fall outside a later render-time window and
        // vanish from this section, leaving --check failing with no visible explanation. Published is
        // guaranteed non-null when RecencyStatus is within-window (RecencyEvaluator returns
        // NotApplicable for a null date), so it is used only for the "N days ago" display label.
        var now = DateTimeOffset.UtcNow;
        var recent = result.Packages
            .Where(p => p.RecencyStatus is RecencyStatus.WithinWindowUnaccepted or RecencyStatus.WithinWindowAccepted)
            .Select(p => (pkg: p, days: p.Published is not null ? (int)(now - p.Published.Value).TotalDays : 0))
            .OrderBy(x => x.days)
            .ThenBy(x => x.pkg.PackageId, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        AnsiConsole.MarkupLine(
            $"[yellow]Recently published packages (within {threshold} days -- higher supply chain risk):[/]");

        if (recent.Length == 0)
        {
            AnsiConsole.MarkupLine($"[green]  No packages published within the last {threshold} days.[/]");
            Console.WriteLine();
            return;
        }

        // Split by acceptance, not trust: a within-window version fails the recency gate until it is
        // accepted via a trustedRecent entry -- even a verified/trusted package. Accepted entries have
        // passed the gate and are informational only.
        var unaccepted = recent.Where(x => x.pkg.RecencyStatus is RecencyStatus.WithinWindowUnaccepted).ToArray();
        var accepted = recent.Where(x => x.pkg.RecencyStatus is RecencyStatus.WithinWindowAccepted).ToArray();

        // Unaccepted entries are always listed individually  -- these fail the audit until accepted.
        foreach (var (pkg, days) in unaccepted)
        {
            string dayLabel = days == 0 ? "today" : days == 1 ? "1 day ago" : $"{days} days ago";
            string pubDate = pkg.Published!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string trustLabel = TableRenderer.FormatTrustStatus(pkg.TrustStatus);

            AnsiConsole.MarkupLine(
                $"[red]  {Markup.Escape(pkg.PackageId)} {Markup.Escape(pkg.Version)}  published {pubDate} ({dayLabel})  [[{Markup.Escape(trustLabel)}]][/]");
        }

        // Accepted entries (acknowledged via trustedRecent): collapse to a count line unless --verbose.
        if (accepted.Length > 0)
        {
            if (verbose is true)
            {
                foreach (var (pkg, days) in accepted)
                {
                    string dayLabel = days == 0 ? "today" : days == 1 ? "1 day ago" : $"{days} days ago";
                    string pubDate = pkg.Published!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    string trustLabel = TableRenderer.FormatTrustStatus(pkg.TrustStatus);

                    AnsiConsole.MarkupLine(
                        $"[grey]  {Markup.Escape(pkg.PackageId)} {Markup.Escape(pkg.Version)}  published {pubDate} ({dayLabel})  [[{Markup.Escape(trustLabel)}]]  (accepted)[/]");
                }
            }
            else
            {
                string also = unaccepted.Length > 0 ? " also" : "";
                AnsiConsole.MarkupLine(
                    $"[grey]  {accepted.Length} accepted package(s){also} published within {threshold} days  -- use [bold]--verbose[/] for full list.[/]");
            }
        }

        if (unaccepted.Length == 0 && accepted.Length == 0)
        {
            AnsiConsole.MarkupLine($"[green]  No packages published within the last {threshold} days need acceptance.[/]");
        }
        else if (unaccepted.Length == 0)
        {
            AnsiConsole.MarkupLine($"[green]  No unaccepted packages published within the last {threshold} days.[/]");
        }

        // Recency gate guidance: these packages fail the audit until explicitly accepted.
        if (unaccepted.Length > 0)
        {
            Console.WriteLine();
            AnsiConsole.MarkupLine(
                "[yellow]  The above fail the audit until accepted. Review with [bold]nuget-audit preview-update <id> --version <ver>[/] (inspect targets/scripts),[/]");
            AnsiConsole.MarkupLine(
                "[yellow]  then [bold]nuget-audit trust-recent <id> --version <ver> --note \"...\"[/] -- or wait out the window if anything looks off.[/]");
        }

        Console.WriteLine();
    }

    /// <summary>
    /// Renders the recency-acknowledgment health report: INFO-level notes about acknowledgments that are
    /// aged out / orphaned (safe to remove via <c>trust-recent --clean</c>) or dangling (accepted but the
    /// package is still untrusted). Never affects the exit code. In <paramref name="msbuild"/> mode the
    /// notes are emitted as plain stdout lines with no canonical NA code, so MSBuild never promotes them
    /// to warnings/errors (which would gate the build under TreatWarningsAsErrors).
    /// </summary>
    /// <param name="result">The audit result.</param>
    /// <param name="msbuild">When true, emit plain stdout lines instead of Spectre markup.</param>
    private static void RenderAcknowledgmentHealth(AuditResult result, bool msbuild)
    {
        var (aged, orphaned, dangling) = CommandHelpers.ClassifyAcknowledgments(result);
        int stale = aged.Count + orphaned.Count;

        if (stale == 0 && dangling.Count == 0)
        {
            return;
        }

        if (msbuild is true)
        {
#pragma warning disable CA1303
            if (stale > 0)
            {
                Console.WriteLine(
                    $"nuget-audit: note: {stale} recency acknowledgment(s) are no longer needed; run 'nuget-audit trust-recent --clean' to remove.");
            }

            foreach (var entry in dangling)
            {
                Console.WriteLine(
                    $"nuget-audit: note: recency acknowledgment for '{entry.Id}' {entry.Version} is incomplete (package still untrusted); complete with 'nuget-audit trust-recent {entry.Id} --version {entry.Version} --note \"...\"' or remove it.");
            }
#pragma warning restore CA1303
            return;
        }

        Console.WriteLine();

        if (stale > 0)
        {
            AnsiConsole.MarkupLine(
                $"[grey]{stale} recency acknowledgment(s) are no longer needed (aged out or no longer referenced); run [bold]nuget-audit trust-recent --clean[/] to remove.[/]");
        }

        foreach (var entry in dangling)
        {
            AnsiConsole.MarkupLine(
                $"[yellow]Recency accepted for {Markup.Escape(entry.Id)} {Markup.Escape(entry.Version)} but the package is still untrusted -- complete with [bold]trust-recent[/] or remove the acknowledgment.[/]");
        }
    }

    /// <summary>
    /// Renders the executable content alert section for packages needing review that also have exec content.
    /// </summary>
    /// <param name="result">The audit result.</param>
    private static void RenderExecContentAlert(AuditResult result)
    {
        var execReview = result.Packages
            .Where(p => CommandHelpers.NeedsReview.Contains(p.TrustStatus)
                && p.ExecutableContent is not null
                && p.ExecutableContent.Length > 0)
            .OrderBy(p => p.TrustStatus)
            .ThenBy(p => p.PackageId, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (execReview.Length == 0)
        {
            return;
        }

        AnsiConsole.MarkupLine("[red bold]=== Packages needing review with executable content ===[/]");

        foreach (var pkg in execReview)
        {
            string trustLabel = TableRenderer.FormatTrustStatus(pkg.TrustStatus);
            string exec = string.Join(", ", pkg.ExecutableContent!);
            AnsiConsole.MarkupLine(
                $"[red]  {Markup.Escape(pkg.PackageId)} {Markup.Escape(pkg.Version)}  [[{Markup.Escape(trustLabel)}]]  {Markup.Escape(exec)}[/]");
        }

        Console.WriteLine();
    }

    /// <summary>
    /// Renders the "ACTION REQUIRED" banner when any package has VersionChanged status.
    /// </summary>
    /// <param name="result">The audit result.</param>
    private static void RenderActionRequired(AuditResult result)
    {
        int versionChanged = result.Packages.Count(p => p.TrustStatus == TrustStatus.VersionChanged);

        if (versionChanged == 0)
        {
            return;
        }

        AnsiConsole.MarkupLine("[red bold]ACTION REQUIRED: One or more previously trusted packages have a new version.[/]");
        AnsiConsole.MarkupLine("[red]  Review the new version and update your trustedPackages entry if satisfied.[/]");
        AnsiConsole.MarkupLine("[red]  Run --package-list to see formatted entries.[/]");
        Console.WriteLine();
    }

    /// <summary>
    /// Renders dotnet nuget why commands for transitive packages needing review.
    /// Always limited to NeedsReview statuses regardless of the display mode  -- suppressed
    /// packages and verified/trusted packages are excluded from why-command output.
    /// </summary>
    /// <param name="renderedTransitives">The transitive packages that were actually shown in the table.</param>
    /// <param name="path">The solution/project path to pass to dotnet nuget why.</param>
    private static void RenderTransitiveNuGetWhy(PackageInfo[] renderedTransitives, string path)
    {
        var attentionTransitive = renderedTransitives
            .Where(p => CommandHelpers.NeedsReview.Contains(p.TrustStatus))
            .GroupBy(p => p.PackageId, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(p => p.PackageId, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (attentionTransitive.Length == 0)
        {
            return;
        }

        AnsiConsole.MarkupLine(
            "[yellow]For transitive packages needing attention, use 'dotnet nuget why' to trace the chain:[/]");

        foreach (var pkg in attentionTransitive)
        {
            AnsiConsole.MarkupLine(
                $"[cyan]  dotnet nuget why \"{Markup.Escape(path)}\" {Markup.Escape(pkg.PackageId)}[/]");
        }

        Console.WriteLine();
    }

    /// <summary>
    /// Renders Package Source Mapping and lock file advisories.
    /// </summary>
    /// <param name="result">The audit result.</param>
    private static void RenderAdvisories(AuditResult result)
    {
        if (result.PsmStatus == PackageSourceMappingStatus.NotConfigured)
        {
            AnsiConsole.MarkupLine("[red bold]SECURITY ADVISORY: Package Source Mapping is not configured.[/]");
            AnsiConsole.MarkupLine(
                "[yellow]  Without it, NuGet may resolve packages from unintended feeds, enabling[/]");
            AnsiConsole.MarkupLine(
                "[yellow]  dependency confusion attacks. Run [bold]nuget-audit explain psm[/] for details.[/]");
            Console.WriteLine();
        }

        switch (result.LockFileStatus)
        {
            case LockFileStatus.NoLockFile:
                AnsiConsole.MarkupLine("[red bold]SECURITY ADVISORY: No packages.lock.json found.[/]");
                AnsiConsole.MarkupLine(
                    "[yellow]  Without a lock file, dotnet restore can silently pull in changed or[/]");
                AnsiConsole.MarkupLine(
                    "[yellow]  compromised packages. Run [bold]nuget-audit explain lock-files[/] for setup steps.[/]");
                Console.WriteLine();
                break;

            case LockFileStatus.LockFileNoEnforcement:
                AnsiConsole.MarkupLine(
                    "[red bold]SECURITY ADVISORY: packages.lock.json found but RestoreLockedMode is not set.[/]");
                AnsiConsole.MarkupLine(
                    "[yellow]  Add RestoreLockedMode=true to Directory.Build.props to enforce the lock[/]");
                AnsiConsole.MarkupLine(
                    "[yellow]  on all machines. Run [bold]nuget-audit explain lock-files[/] for details.[/]");
                Console.WriteLine();
                break;

            case LockFileStatus.LockedEnforcedNoBuildTarget:
                AnsiConsole.MarkupLine(
                    "[red bold]SECURITY ADVISORY: RestoreLockedMode=true is set but no Directory.Build.targets with a nuget-audit invocation was found.[/]");
                AnsiConsole.MarkupLine(
                    "[yellow]  It enforces --check before each Visual Studio build. Run [bold]nuget-audit init[/] to create it.[/]");
                Console.WriteLine();
                break;

            case LockFileStatus.LockedAndEnforced:
            default:
                break;
        }

        if (result.HasNonPreventiveBuildTarget is true)
        {
            AnsiConsole.MarkupLine(
                "[red bold]SECURITY ADVISORY: the pre-build gate in Directory.Build.targets uses BeforeTargets=\"Build\".[/]");
            AnsiConsole.MarkupLine(
                "[yellow]  That hook runs after compilation, so it does not stop the build before an[/]");
            AnsiConsole.MarkupLine(
                "[yellow]  assembly is produced. Re-run [bold]nuget-audit init --force-targets[/] to regenerate the[/]");
            AnsiConsole.MarkupLine(
                "[yellow]  preventive gate (it hooks BeforeBuild instead).[/]");
            Console.WriteLine();
        }
    }


    #endregion
}
