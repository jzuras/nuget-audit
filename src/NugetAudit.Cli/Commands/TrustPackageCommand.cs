using NugetAudit.Core.Configuration;
using NugetAudit.Core.Models;
using Spectre.Console;
using System.CommandLine;
using System.Text.Json;

namespace NugetAudit.Cli.Commands;

/// <summary>
/// Builds the <c>trust-package</c> subcommand: adds or updates a package/version entry
/// in the trusted packages list in TrustConfig.json.
/// </summary>
internal static class TrustPackageCommand
{
    /// <summary>
    /// Creates and returns the configured <c>trust-package</c> <see cref="Command"/>.
    /// </summary>
    /// <returns>A configured System.CommandLine <see cref="Command"/> for the trust-package subcommand.</returns>
    internal static Command Create()
    {
        var idArg = new Argument<string>("id")
        {
            Description = "The NuGet package identifier.",
        };

        var versionArg = new Argument<string>("version")
        {
            Description = "The package version to trust.",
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

        var addOption = new Option<bool>("--add")
        {
            Description = "Add this version as an additional trusted entry instead of replacing the existing version for the same package id. Use when multiple versions of the same package must be trusted at once.",
        };

        var command = new Command("trust-package", "Add or update a package/version entry in the trusted packages list in TrustConfig.json.")
        {
            idArg,
            versionArg,
            pathOption,
            trustConfigOption,
            addOption,
        };

        command.SetAction(parseResult =>
        {
            string id = parseResult.GetValue(idArg) ?? string.Empty;
            string version = parseResult.GetValue(versionArg) ?? string.Empty;
            string path = parseResult.GetValue(pathOption) ?? ".";
            string? trustConfig = parseResult.GetValue(trustConfigOption);
            bool add = parseResult.GetValue(addOption);

            if (CommandHelpers.HasQuotedTrailingBackslash(path) || CommandHelpers.HasQuotedTrailingBackslash(trustConfig))
            {
                CommandHelpers.RenderTrailingBackslashError();
                Environment.ExitCode = 1;
                return;
            }

            Environment.ExitCode = RunTrustPackage(id, version, path, trustConfig, add);
        });

        return command;
    }

    #region Core Logic

    /// <summary>
    /// Loads TrustConfig.json, adds or updates the package entry, and saves.
    /// By default, if an entry for the same package ID already exists with a different version,
    /// the version is replaced (re-trust migration). When <paramref name="add"/> is <see langword="true"/>,
    /// the new version is appended as an additional entry instead, so multiple versions of the same
    /// package id can be trusted simultaneously.
    /// Returns the process exit code.
    /// </summary>
    /// <param name="id">The NuGet package identifier.</param>
    /// <param name="version">The version to trust.</param>
    /// <param name="path">The --path option value.</param>
    /// <param name="trustConfigPath">The --trust-config option value, or null.</param>
    /// <param name="add">
    /// When <see langword="true"/>, append this version alongside any existing versions of the same id
    /// instead of replacing them.
    /// </param>
    /// <returns>0 on success, 1 on error.</returns>
    internal static int RunTrustPackage(string id, string version, string path, string? trustConfigPath, bool add = false)
    {
        string configPath = CommandHelpers.ResolveTrustConfigPath(path, trustConfigPath);

        TrustConfig config;

        try
        {
            config = new TrustConfigLoader().Load(configPath);
        }
        catch (FileNotFoundException)
        {
            AnsiConsole.MarkupLine($"[red]Error: TrustConfig.json not found at:[/] [white]{Markup.Escape(configPath)}[/]");
            AnsiConsole.MarkupLine("[yellow]  Run [bold]nuget-audit init[/] to create one.[/]");
            return 1;
        }
        catch (JsonException)
        {
            AnsiConsole.MarkupLine($"[red]Error: '{Markup.Escape(configPath)}' is not a valid JSON file.[/]");
            return 1;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            AnsiConsole.MarkupLine($"[red]Error: {Markup.Escape(ex.Message)}[/]");
            return 1;
        }

        bool exactExists = config.TrustedPackages
            .Any(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)
                && string.Equals(p.Version, version, StringComparison.Ordinal));

        if (exactExists is true)
        {
            AnsiConsole.MarkupLine(
                $"[yellow]'{Markup.Escape(id)} {Markup.Escape(version)}' is already in trustedPackages — no change made.[/]");
            return 0;
        }

        var existing = config.TrustedPackages
            .FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

        // Replace (re-trust migration) only when the id already exists AND --add was not passed.
        // Otherwise append: a brand-new id, or --add keeping existing versions of the same id.
        bool replaced = existing is not null && add is false;

        TrustedPackageEntry[] packages;
        bool placeholderRemoved = false;

        if (replaced is true)
        {
            // Update the version for the existing entry (handles VersionChanged re-trust).
            // Distinct collapses the case where the id already had several --add'd versions:
            // replacing them all with one new version would otherwise leave identical duplicates
            // (TrustedPackageEntry is a record, so equality is by id + version).
            packages = config.TrustedPackages
                .Select(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase) is true
                    ? p with { Version = version }
                    : p)
                .Distinct()
                .ToArray();
        }
        else
        {
            // Remove the init placeholder when the first real entry is added.
            var withoutPlaceholder = config.TrustedPackages
                .Where(p => string.Equals(p.Id, "EXAMPLE.PACKAGE", StringComparison.OrdinalIgnoreCase) is false)
                .ToArray();
            placeholderRemoved = withoutPlaceholder.Length < config.TrustedPackages.Length;
            packages = [.. withoutPlaceholder, new TrustedPackageEntry(id, version)];
        }

        var updated = config with { TrustedPackages = packages };

        try
        {
            new TrustConfigSaver().Save(updated, configPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AnsiConsole.MarkupLine($"[red]Error saving TrustConfig.json: {Markup.Escape(ex.Message)}[/]");
            return 1;
        }

        if (replaced is true)
        {
            AnsiConsole.MarkupLine(
                $"[green]Updated '[bold]{Markup.Escape(existing!.Id)}[/]' {Markup.Escape(existing.Version)} → {Markup.Escape(version)} in:[/] [white]{Markup.Escape(configPath)}[/]");
            AnsiConsole.MarkupLine(
                "[grey]  Use [bold]--add[/] to trust multiple versions of the same package instead of replacing.[/]");
        }
        else
        {
            if (placeholderRemoved is true)
            {
                AnsiConsole.MarkupLine("[grey]  Removed EXAMPLE.PACKAGE placeholder.[/]");
            }

            AnsiConsole.MarkupLine(
                $"[green]Added '[bold]{Markup.Escape(id)} {Markup.Escape(version)}[/]' to trustedPackages in:[/] [white]{Markup.Escape(configPath)}[/]");

            if (add is true && existing is not null)
            {
                int versionCount = packages.Count(
                    p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase) is true);
                AnsiConsole.MarkupLine(
                    $"[grey]  Now trusting {versionCount} versions of '{Markup.Escape(id)}'.[/]");
            }
        }

        return 0;
    }

    #endregion

    #region Private Helpers


    #endregion
}
