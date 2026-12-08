using System.CommandLine;
using NugetAudit.Cli.Commands;
#if INCLUDE_UI
using NugetAudit.Cli;
#endif

namespace NugetAudit.Cli;

/// <summary>
/// Entry point for the nuget-audit dotnet global tool.
/// Branches between headless CLI mode and Blazor Server GUI mode based on the invocation style.
/// </summary>
internal static class Program
{
    /// <summary>
    /// Main entry point. Dispatches to the Blazor GUI when invoked with --ui,
    /// otherwise builds the System.CommandLine pipeline and invokes the appropriate subcommand.
    /// </summary>
    /// <param name="args">Command-line arguments.</param>
    /// <returns>Process exit code.</returns>
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;

#if INCLUDE_UI
        if (IsGuiInvocation(args))
        {
            return await WebHostRunner.RunAsync(args);
        }
#endif

        var rootCommand = new RootCommand("NuGet package security audit tool for .NET solutions.");

#if INCLUDE_UI
        var uiCommand = new Command("ui", "Open the interactive browser UI (Blazor Server at http://localhost:5150).");
        uiCommand.Options.Add(new Option<string>("--path") { Description = "Path to the solution, project, or directory to pre-fill in the UI." });
        uiCommand.Options.Add(new Option<int>("--port") { Description = "Port to listen on (default: 5150)." });
        rootCommand.Subcommands.Add(uiCommand);
#endif

        rootCommand.Subcommands.Add(AuditCommand.Create());
        rootCommand.Subcommands.Add(PreviewUpdateCommand.Create());
        rootCommand.Subcommands.Add(PreviewRestoreCommand.Create());
        rootCommand.Subcommands.Add(InitCommand.Create());
        rootCommand.Subcommands.Add(TrustOwnerCommand.Create());
        rootCommand.Subcommands.Add(TrustPackageCommand.Create());
        rootCommand.Subcommands.Add(TrustRecentCommand.Create());
        rootCommand.Subcommands.Add(GuideCommand.Create());
        rootCommand.Subcommands.Add(ExplainCommand.Create());

        var parseResult = rootCommand.Parse(args);

        // Errors resolved at the root level (no recognised subcommand). Suppress the raw parse-error
        // noise and show help instead. But distinguish the two cases: being invoked with no arguments
        // at all is the normal "show help" case (exit 0), whereas anything the user actually typed that
        // failed to parse at the root — an unrecognised command (e.g. a typo'd subcommand) or option —
        // is a failed invocation and must exit non-zero, so a build gate invoking the tool fails closed
        // rather than passing and caching a sentinel though the audit never ran.
        if (parseResult.Errors.Count > 0 && parseResult.CommandResult.Command == rootCommand)
        {
            // Being invoked with no arguments at all is the normal "show help" case (exit 0).
            if (args.Length == 0)
            {
                await rootCommand.Parse(["--help"]).InvokeAsync();
                return 0;
            }

            // Anything the user actually typed that failed to parse at the root — an unrecognised
            // command (e.g. a typo'd subcommand) or option — is a failed invocation. Print a terse
            // error rather than dumping the whole help text, and exit non-zero so a build gate invoking
            // the tool fails closed rather than passing and caching a sentinel though the audit never ran.
            foreach (var error in parseResult.Errors)
            {
                await Console.Error.WriteLineAsync(error.Message);
            }

            await Console.Error.WriteLineAsync("Run 'nuget-audit --help' for usage.");
            return 2;
        }

        // A subcommand parse failure (e.g. an unrecognized option) must exit non-zero: the command
        // action never runs, so it never sets Environment.ExitCode, which would otherwise stay 0 and
        // let a failed invocation masquerade as success — a build gate would then pass and cache its
        // sentinel despite the audit never running. Exit code 2 marks "tool error / misuse", matching
        // the audit command's contract (0 clean, 1 findings, 2 could-not-run) so a gate can fail closed.
        if (parseResult.Errors.Count > 0)
        {
            await parseResult.InvokeAsync();
            return 2;
        }

        // Return the invocation result when it is non-zero, falling back to Environment.ExitCode
        // otherwise. A command action that lets an exception escape causes InvokeAsync to return
        // non-zero while Environment.ExitCode stays 0 — without this, such a crash would exit 0 and
        // masquerade as success (fail-open for a build gate; it also masked a crash as a passing test).
        int invokeResult = await parseResult.InvokeAsync();
        return invokeResult != 0 ? invokeResult : Environment.ExitCode;
    }

#if INCLUDE_UI
    /// <summary>
    /// Determines whether this invocation should launch the Blazor GUI rather than run headless.
    /// GUI mode is used only when --ui or ui is explicitly specified.
    /// </summary>
    /// <param name="args">Command-line arguments.</param>
    /// <returns>True if the GUI should be launched; false for headless CLI mode.</returns>
    private static bool IsGuiInvocation(string[] args)
    {
        return args.Any(a => a is "--ui" or "ui");
    }
#endif
}
