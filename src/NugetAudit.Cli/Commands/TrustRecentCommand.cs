using NugetAudit.Core;
using NugetAudit.Core.Configuration;
using NugetAudit.Core.Models;
using NugetAudit.Core.Services;
using NugetAudit.Core.Trust;
using Spectre.Console;
using System.CommandLine;
using System.Globalization;
using System.Text.Json;

namespace NugetAudit.Cli.Commands;

/// <summary>
/// Builds the <c>trust-recent</c> subcommand: accepts a specific recently-published package version
/// (writing a <c>trustedRecent</c> acknowledgment and, when the package is not already trusted, a
/// durable <c>trustedPackages</c> entry), or with <c>--clean</c> removes acknowledgments that are no
/// longer needed.
/// </summary>
internal static class TrustRecentCommand
{
    /// <summary>
    /// Creates and returns the configured <c>trust-recent</c> <see cref="Command"/>.
    /// </summary>
    /// <returns>A configured System.CommandLine <see cref="Command"/> for the trust-recent subcommand.</returns>
    internal static Command Create()
    {
        var idArg = new Argument<string?>("id")
        {
            Description = "The NuGet package identifier to accept. Omit when using --clean.",
            Arity = ArgumentArity.ZeroOrOne,
        };

        var versionOption = new Option<string?>("--version")
        {
            Description = "The specific version to accept. Required unless using --clean.",
        };

        var pathOption = new Option<string>("--path")
        {
            Description = "Path to the solution, project, or directory containing TrustConfig.json.",
            DefaultValueFactory = _ => ".",
        };

        var trustConfigOption = new Option<string?>("--trust-config")
        {
            Description = "Path to TrustConfig.json, or a directory containing it. Defaults to the solution directory.",
        };

        var noteOption = new Option<string?>("--note")
        {
            Description = "Required. A short note explaining why this recent version was reviewed and accepted (recorded in TrustConfig.json as an audit trail).",
        };

        var cleanOption = new Option<bool>("--clean")
        {
            Description = "Remove recency acknowledgments that are no longer needed (versions aged past the window, or no longer referenced). Dangling entries (accepted but still untrusted) are flagged, not removed.",
        };

        var command = new Command(
            "trust-recent",
            "Accept a recently-published package version so it passes the recency gate, or --clean stale acknowledgments.")
        {
            idArg,
            versionOption,
            pathOption,
            trustConfigOption,
            noteOption,
            cleanOption,
        };

        command.SetAction(async (parseResult, ct) =>
        {
            string? id = parseResult.GetValue(idArg);
            string? version = parseResult.GetValue(versionOption);
            string path = parseResult.GetValue(pathOption) ?? ".";
            string? trustConfig = parseResult.GetValue(trustConfigOption);
            string? note = parseResult.GetValue(noteOption);
            bool clean = parseResult.GetValue(cleanOption);

            if (CommandHelpers.HasQuotedTrailingBackslash(path) || CommandHelpers.HasQuotedTrailingBackslash(trustConfig))
            {
                CommandHelpers.RenderTrailingBackslashError();
                Environment.ExitCode = 1;
                return;
            }

            if (clean is true)
            {
                if (string.IsNullOrWhiteSpace(id) is false
                    || string.IsNullOrWhiteSpace(version) is false
                    || string.IsNullOrWhiteSpace(note) is false)
                {
                    AnsiConsole.MarkupLine("[yellow]Note: --clean ignores the id, --version, and --note arguments.[/]");
                }

                Environment.ExitCode = await RunCleanAsync(path, trustConfig, ct);
                return;
            }

            if (string.IsNullOrWhiteSpace(id) is true || string.IsNullOrWhiteSpace(version) is true)
            {
                AnsiConsole.MarkupLine("[red]Error: an 'id' argument and a --version are required (or use --clean).[/]");
                Environment.ExitCode = 1;
                return;
            }

            if (string.IsNullOrWhiteSpace(note) is true)
            {
                AnsiConsole.MarkupLine("[red]Error: a --note is required.[/] Explain why this recent version was reviewed and accepted -- it is recorded as an audit trail.");
                Environment.ExitCode = 1;
                return;
            }

            Environment.ExitCode = await RunAddAsync(id, version, note, path, trustConfig, ct);
        });

        return command;
    }

    #region Add

    /// <summary>
    /// Accepts a recent package version: writes the <c>trustedRecent</c> acknowledgment and, when the
    /// package is not already trusted (by owner or package), also adds/updates the durable
    /// <c>trustedPackages</c> entry so the version passes both the recency and trust gates. Evaluates
    /// the package against nuget.org to decide whether the trusted-package step is needed.
    /// </summary>
    /// <param name="id">The NuGet package identifier.</param>
    /// <param name="version">The version to accept.</param>
    /// <param name="note">The reviewer's note (required).</param>
    /// <param name="path">The --path option value.</param>
    /// <param name="trustConfigPath">The --trust-config option value, or null.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>0 on success, 1 on error.</returns>
    internal static async Task<int> RunAddAsync(
        string id,
        string version,
        string note,
        string path,
        string? trustConfigPath,
        CancellationToken ct)
    {
        string configPath = CommandHelpers.ResolveTrustConfigPath(path, trustConfigPath);

        if (TryLoadConfig(configPath, out TrustConfig config) is false)
        {
            return 1;
        }

        // Evaluate the package's trust against the current config to decide whether accepting its
        // recency also requires a durable trusted-package entry. Network failures fall back to
        // adding the entry (fail-safe: ensure the accepted version is trusted).
        bool evalFailed = false;
        PackageInfo? pkgInfo = null;

        try
        {
            var services = new ServiceCollection();
            services.AddNugetAuditCoreServices();
            using var provider = services.BuildServiceProvider();
            var auditRunner = provider.GetRequiredService<IAuditRunner>();
            pkgInfo = await auditRunner.EvaluateSingleAsync(id, version, config, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            evalFailed = true;
            AnsiConsole.MarkupLine(
                $"[yellow]Warning: could not verify '{Markup.Escape(id)}' against nuget.org ({Markup.Escape(ex.Message)}).[/]");
        }

        // Record the resolved version (nuget.org's normalized form) rather than whatever the user
        // typed, so the acknowledgment and any trusted-package entry match exactly what the audit
        // compares against (also the normalized version). Fall back to the typed version if the
        // package could not be evaluated.
        string effectiveVersion = pkgInfo?.Version ?? version;

        // Warn (but proceed) when the version is not actually within the recency window.
        if (evalFailed is false && pkgInfo is not null)
        {
            var status = RecencyEvaluator.Evaluate(
                pkgInfo.Published, config.RecentDaysThreshold, DateTimeOffset.UtcNow,
                config.TrustedRecent, id, effectiveVersion);

            if (status is RecencyStatus.NotApplicable)
            {
                AnsiConsole.MarkupLine(
                    $"[yellow]Note: '{Markup.Escape(id)} {Markup.Escape(effectiveVersion)}' is not within the recency window ({config.RecentDaysThreshold} days).[/]");
                AnsiConsole.MarkupLine("[yellow]  It does not need a recency acknowledgment; [bold]trust-package[/] may be what you want. Proceeding anyway.[/]");
            }
        }

        bool ackExists = config.TrustedRecent.Any(r =>
            string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase)
            && string.Equals(r.Version, effectiveVersion, StringComparison.Ordinal));

        TrustConfig updated = config;

        if (ackExists is false)
        {
            string today = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            updated = updated with
            {
                TrustedRecent = [.. updated.TrustedRecent, new TrustedRecentEntry(id, effectiveVersion, today, note)],
            };
        }

        // Ensure the trust gate is satisfiable: add a trusted-package entry unless the package is
        // already trusted (by owner or package). When evaluation failed, add it to be safe.
        bool needsTrust = evalFailed is true
            || (pkgInfo is not null && CommandHelpers.NeedsReview.Contains(pkgInfo.TrustStatus));

        bool exactTrustExists = config.TrustedPackages.Any(p =>
            string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)
            && string.Equals(p.Version, effectiveVersion, StringComparison.Ordinal));

        bool trustAdded = false;

        if (needsTrust is true && exactTrustExists is false)
        {
            updated = UpsertTrustedPackage(updated, id, effectiveVersion);
            trustAdded = true;
        }

        if (ackExists is true && trustAdded is false)
        {
            AnsiConsole.MarkupLine(
                $"[yellow]'{Markup.Escape(id)} {Markup.Escape(effectiveVersion)}' is already accepted -- no change made.[/]");

            if (string.Equals(note, FindExistingNote(config, id, effectiveVersion), StringComparison.Ordinal) is false)
            {
                AnsiConsole.MarkupLine("[grey]  (the existing note was kept; remove and re-add the entry to change it.)[/]");
            }

            return 0;
        }

        try
        {
            new TrustConfigSaver().Save(updated, configPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AnsiConsole.MarkupLine($"[red]Error saving TrustConfig.json: {Markup.Escape(ex.Message)}[/]");
            return 1;
        }

        if (ackExists is false)
        {
            AnsiConsole.MarkupLine(
                $"[green]Accepted recent version '[bold]{Markup.Escape(id)} {Markup.Escape(effectiveVersion)}[/]' in trustedRecent:[/] [white]{Markup.Escape(configPath)}[/]");
        }

        if (trustAdded is true)
        {
            string reason = evalFailed is true
                ? "trust could not be verified -- added to be safe"
                : "not already trusted";
            AnsiConsole.MarkupLine(
                $"[grey]  Also added '{Markup.Escape(id)} {Markup.Escape(effectiveVersion)}' to trustedPackages ({reason}).[/]");
        }
        else if (evalFailed is true)
        {
            AnsiConsole.MarkupLine(
                $"[grey]  '{Markup.Escape(id)} {Markup.Escape(effectiveVersion)}' is already in trustedPackages -- left as-is (trust could not be verified).[/]");
        }
        else
        {
            AnsiConsole.MarkupLine("[grey]  Owner/package already trusted -- no trustedPackages entry needed.[/]");
        }

        return 0;
    }

    /// <summary>
    /// Returns the note on an existing matching <c>trustedRecent</c> entry, or null when none matches.
    /// Used only to tell the user their new note was not applied on a no-op re-run.
    /// </summary>
    /// <param name="config">The loaded configuration.</param>
    /// <param name="id">The package identifier (matched case-insensitively).</param>
    /// <param name="version">The version (matched ordinally).</param>
    /// <returns>The existing note, or null.</returns>
    private static string? FindExistingNote(TrustConfig config, string id, string version) =>
        config.TrustedRecent
            .FirstOrDefault(r =>
                string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase)
                && string.Equals(r.Version, version, StringComparison.Ordinal))?.Note;

    #endregion

    #region Clean

    /// <summary>
    /// Removes recency acknowledgments that are no longer needed. Runs a full audit to classify each
    /// <c>trustedRecent</c> entry: <b>aged-out</b> (its version is now outside the recency window) and
    /// <b>orphaned</b> (no longer referenced in the solution) are removed; <b>dangling</b> entries
    /// (accepted but the package is still untrusted) are flagged and kept.
    /// </summary>
    /// <param name="path">The --path option value.</param>
    /// <param name="trustConfigPath">The --trust-config option value, or null.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>0 on success, 1 on error.</returns>
    internal static async Task<int> RunCleanAsync(string path, string? trustConfigPath, CancellationToken ct)
    {
        string configPath = CommandHelpers.ResolveTrustConfigPath(path, trustConfigPath);

        if (TryLoadConfig(configPath, out TrustConfig config) is false)
        {
            return 1;
        }

        if (config.TrustedRecent.Length == 0)
        {
            AnsiConsole.MarkupLine("[green]No recency acknowledgments to clean.[/]");
            return 0;
        }

        AuditResult result;

        try
        {
            var services = new ServiceCollection();
            services.AddNugetAuditCoreServices();
            using var provider = services.BuildServiceProvider();
            var auditRunner = provider.GetRequiredService<IAuditRunner>();

            var options = new AuditOptions(path, ShowAll: true, PackageList: false, IncludeExisting: false, Check: false, trustConfigPath);
            result = await auditRunner.RunAuditAsync(options, progress: null, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AnsiConsole.MarkupLine($"[red]Error: could not audit the solution to classify acknowledgments: {Markup.Escape(ex.Message)}[/]");
            return 1;
        }

        var (aged, orphaned, dangling) = CommandHelpers.ClassifyAcknowledgments(result);

        int removedCount = aged.Count + orphaned.Count;

        if (removedCount > 0)
        {
            // Keep everything not classified as aged-out or orphaned (healthy + dangling).
            var keep = config.TrustedRecent
                .Where(e => aged.Contains(e) is false && orphaned.Contains(e) is false)
                .ToArray();

            try
            {
                new TrustConfigSaver().Save(config with { TrustedRecent = keep }, configPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AnsiConsole.MarkupLine($"[red]Error saving TrustConfig.json: {Markup.Escape(ex.Message)}[/]");
                return 1;
            }
        }

        foreach (var entry in aged)
        {
            AnsiConsole.MarkupLine(
                $"[grey]Removed '{Markup.Escape(entry.Id)} {Markup.Escape(entry.Version)}' -- aged past the recency window.[/]");
        }

        foreach (var entry in orphaned)
        {
            AnsiConsole.MarkupLine(
                $"[grey]Removed '{Markup.Escape(entry.Id)} {Markup.Escape(entry.Version)}' -- no longer referenced in the solution.[/]");
        }

        foreach (var entry in dangling)
        {
            AnsiConsole.MarkupLine(
                $"[yellow]Kept '{Markup.Escape(entry.Id)} {Markup.Escape(entry.Version)}' -- accepted for recency but the package is still untrusted.[/]");
            AnsiConsole.MarkupLine(
                $"[yellow]  Run [bold]nuget-audit trust-recent {Markup.Escape(entry.Id)} {Markup.Escape(entry.Version)} --note \"...\"[/] to complete trust, or remove it manually.[/]");
        }

        if (removedCount > 0)
        {
            AnsiConsole.MarkupLine(
                $"[green]Removed {removedCount} stale acknowledgment(s) from:[/] [white]{Markup.Escape(configPath)}[/]");
        }
        else if (dangling.Count > 0)
        {
            AnsiConsole.MarkupLine(
                $"[green]Nothing to remove; {dangling.Count} dangling acknowledgment(s) flagged above need attention.[/]");
        }
        else
        {
            AnsiConsole.MarkupLine("[green]All recency acknowledgments are current -- nothing to clean.[/]");
        }

        return 0;
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Loads TrustConfig.json, rendering a friendly error and returning false on failure.
    /// </summary>
    /// <param name="configPath">The resolved path to TrustConfig.json.</param>
    /// <param name="config">The loaded configuration when successful.</param>
    /// <returns>True when the config loaded; false when an error was rendered.</returns>
    private static bool TryLoadConfig(string configPath, out TrustConfig config)
    {
        try
        {
            config = new TrustConfigLoader().Load(configPath);
            return true;
        }
        catch (FileNotFoundException)
        {
            AnsiConsole.MarkupLine($"[red]Error: TrustConfig.json not found at:[/] [white]{Markup.Escape(configPath)}[/]");
            AnsiConsole.MarkupLine("[yellow]  Run [bold]nuget-audit init[/] to create one.[/]");
        }
        catch (JsonException)
        {
            AnsiConsole.MarkupLine($"[red]Error: '{Markup.Escape(configPath)}' is not a valid JSON file.[/]");
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            AnsiConsole.MarkupLine($"[red]Error: {Markup.Escape(ex.Message)}[/]");
        }

        config = null!;
        return false;
    }

    /// <summary>
    /// Returns a copy of the configuration with a trusted-package entry for the given id upserted:
    /// the version is replaced when the id already exists (resolving a VersionChanged), otherwise a new
    /// entry is appended (removing the init EXAMPLE.PACKAGE placeholder on first real entry).
    /// </summary>
    /// <param name="config">The configuration to update.</param>
    /// <param name="id">The NuGet package identifier.</param>
    /// <param name="version">The version to trust.</param>
    /// <returns>The updated configuration.</returns>
    internal static TrustConfig UpsertTrustedPackage(TrustConfig config, string id, string version)
    {
        bool idExists = config.TrustedPackages.Any(p =>
            string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

        TrustedPackageEntry[] packages;

        if (idExists is true)
        {
            packages = config.TrustedPackages
                .Select(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase) is true
                    ? p with { Version = version }
                    : p)
                .Distinct()
                .ToArray();
        }
        else
        {
            var withoutPlaceholder = config.TrustedPackages
                .Where(p => string.Equals(p.Id, "EXAMPLE.PACKAGE", StringComparison.OrdinalIgnoreCase) is false)
                .ToArray();
            packages = [.. withoutPlaceholder, new TrustedPackageEntry(id, version)];
        }

        return config with { TrustedPackages = packages };
    }

    #endregion
}
