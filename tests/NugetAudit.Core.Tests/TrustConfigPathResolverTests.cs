using NugetAudit.Core.Configuration;

namespace NugetAudit.Core.Tests;

/// <summary>
/// Tests for <see cref="TrustConfigPathResolver"/> — in particular the upward walk that lets a
/// project-scoped audit discover a solution-root TrustConfig.json, bounded at the solution root.
/// </summary>
public sealed class TrustConfigPathResolverTests : IDisposable
{
    /// <summary>
    /// Gets an isolated temp directory for each test. It lives under the OS temp root, so there is
    /// no TrustConfig.json anywhere above it to interfere with the walk-up assertions.
    /// </summary>
    private string TempRoot { get; }

    /// <summary>
    /// Initializes a new instance of <see cref="TrustConfigPathResolverTests"/>, creating the temp root.
    /// </summary>
    public TrustConfigPathResolverTests()
    {
        this.TempRoot = Path.Combine(Path.GetTempPath(), "nuget-audit-tcpr-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(this.TempRoot);
    }

    /// <summary>
    /// Deletes the temp root and all its contents.
    /// </summary>
    public void Dispose()
    {
        try
        {
            if (Directory.Exists(this.TempRoot) is true)
            {
                Directory.Delete(this.TempRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    [Fact]
    public void Resolve_ExplicitTrustConfigDirectory_ReturnsFileInside()
    {
        string result = TrustConfigPathResolver.Resolve(this.TempRoot, this.TempRoot);

        Assert.Equal(Path.Combine(this.TempRoot, "TrustConfig.json"), result);
    }

    [Fact]
    public void Resolve_ConfigBesideTarget_ReturnsIt()
    {
        string config = Path.Combine(this.TempRoot, "TrustConfig.json");
        File.WriteAllText(config, "{}");

        string result = TrustConfigPathResolver.Resolve(this.TempRoot, trustConfigPath: null);

        Assert.Equal(config, result);
    }

    [Fact]
    public void Resolve_ProjectInSubfolder_WalksUpToSolutionRootConfig()
    {
        // Solution root has the .slnx and the TrustConfig.json; the project lives one level down.
        File.WriteAllText(Path.Combine(this.TempRoot, "App.slnx"), "<Solution />");
        string config = Path.Combine(this.TempRoot, "TrustConfig.json");
        File.WriteAllText(config, "{}");
        string projDir = Path.Combine(this.TempRoot, "src", "App");
        Directory.CreateDirectory(projDir);
        string csproj = Path.Combine(projDir, "App.csproj");
        File.WriteAllText(csproj, "<Project />");

        string result = TrustConfigPathResolver.Resolve(csproj, trustConfigPath: null);

        Assert.Equal(config, result);
    }

    [Fact]
    public void Resolve_StopsAtSolutionRoot_DoesNotAdoptConfigAboveSolution()
    {
        // A TrustConfig.json sits ABOVE the solution root; the solution root itself has none.
        // The walk-up must stop at the solution root and not adopt the outer config.
        File.WriteAllText(Path.Combine(this.TempRoot, "TrustConfig.json"), "{}");
        string solutionRoot = Path.Combine(this.TempRoot, "solution");
        Directory.CreateDirectory(solutionRoot);
        File.WriteAllText(Path.Combine(solutionRoot, "App.slnx"), "<Solution />");
        string projDir = Path.Combine(solutionRoot, "src", "App");
        Directory.CreateDirectory(projDir);
        string csproj = Path.Combine(projDir, "App.csproj");
        File.WriteAllText(csproj, "<Project />");

        string result = TrustConfigPathResolver.Resolve(csproj, trustConfigPath: null);

        // Falls back to the default at the target directory (a non-existent file = "no config"),
        // never the TrustConfig.json above the solution root.
        Assert.Equal(Path.Combine(projDir, "TrustConfig.json"), result);
        Assert.NotEqual(Path.Combine(this.TempRoot, "TrustConfig.json"), result);
    }

    [Fact]
    public void Resolve_SolutionFileTarget_WithNoConfig_DoesNotWalkAbove()
    {
        // Mirrors KTC01: --path points at a solution file whose directory has no TrustConfig.json,
        // but an ancestor does. The result must be the solution-dir default, not the ancestor config.
        File.WriteAllText(Path.Combine(this.TempRoot, "TrustConfig.json"), "{}");
        string solutionRoot = Path.Combine(this.TempRoot, "solution");
        Directory.CreateDirectory(solutionRoot);
        string slnx = Path.Combine(solutionRoot, "App.slnx");
        File.WriteAllText(slnx, "<Solution />");

        string result = TrustConfigPathResolver.Resolve(slnx, trustConfigPath: null);

        Assert.Equal(Path.Combine(solutionRoot, "TrustConfig.json"), result);
    }

    [Fact]
    public void Resolve_NoConfigAnywhere_ReturnsDefaultAtTargetDir()
    {
        // Mark TempRoot as a repository boundary (.git) so the walk-up stops here deterministically,
        // regardless of whether an ancestor on the test machine happens to hold a TrustConfig.json.
        Directory.CreateDirectory(Path.Combine(this.TempRoot, ".git"));

        string result = TrustConfigPathResolver.Resolve(this.TempRoot, trustConfigPath: null);

        Assert.Equal(Path.Combine(this.TempRoot, "TrustConfig.json"), result);
    }

    [Fact]
    public void Resolve_StopsAtGitRoot_WhenNoSolutionFile()
    {
        // A TrustConfig.json sits ABOVE a .git repo root; the repo has no solution file. The walk-up
        // must stop at the .git boundary and not adopt the outer config, even with no .sln/.slnx.
        File.WriteAllText(Path.Combine(this.TempRoot, "TrustConfig.json"), "{}");
        string repoRoot = Path.Combine(this.TempRoot, "repo");
        Directory.CreateDirectory(Path.Combine(repoRoot, ".git"));
        string projDir = Path.Combine(repoRoot, "src", "App");
        Directory.CreateDirectory(projDir);
        string csproj = Path.Combine(projDir, "App.csproj");
        File.WriteAllText(csproj, "<Project />");

        string result = TrustConfigPathResolver.Resolve(csproj, trustConfigPath: null);

        Assert.Equal(Path.Combine(projDir, "TrustConfig.json"), result);
        Assert.NotEqual(Path.Combine(this.TempRoot, "TrustConfig.json"), result);
    }

    [Fact]
    public void Resolve_FindsConfigAtGitRoot_WhenNoSolutionFile()
    {
        // Config at the .git repo root (no solution file) is discovered by the walk-up.
        string repoRoot = Path.Combine(this.TempRoot, "repo");
        Directory.CreateDirectory(Path.Combine(repoRoot, ".git"));
        string config = Path.Combine(repoRoot, "TrustConfig.json");
        File.WriteAllText(config, "{}");
        string projDir = Path.Combine(repoRoot, "src", "App");
        Directory.CreateDirectory(projDir);
        string csproj = Path.Combine(projDir, "App.csproj");
        File.WriteAllText(csproj, "<Project />");

        string result = TrustConfigPathResolver.Resolve(csproj, trustConfigPath: null);

        Assert.Equal(config, result);
    }
}
