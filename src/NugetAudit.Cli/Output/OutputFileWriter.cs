namespace NugetAudit.Cli.Output;

/// <summary>
/// Shared helper for writing formatted command output to a file. Resolves the full path,
/// validates the parent directory, writes the content, and prints a confirmation line.
/// Used by every formatter that supports the <c>--output</c> option.
/// </summary>
internal static class OutputFileWriter
{
    /// <summary>
    /// Writes <paramref name="content"/> to <paramref name="outputFile"/>, then prints a
    /// confirmation line to stdout naming the resolved path.
    /// </summary>
    /// <param name="outputFile">The output file path (relative or absolute).</param>
    /// <param name="content">The full file content to write.</param>
    /// <param name="formatLabel">The format name used in the confirmation message (e.g. "CSV", "JSON").</param>
    /// <exception cref="DirectoryNotFoundException">Thrown when the parent directory does not exist.</exception>
    internal static void Write(string outputFile, string content, string formatLabel)
    {
        string resolvedPath = Path.GetFullPath(outputFile);
        string? parentDir = Path.GetDirectoryName(resolvedPath);

        if (parentDir is not null && Directory.Exists(parentDir) is false)
        {
            throw new DirectoryNotFoundException(
                $"Output directory does not exist: {parentDir}");
        }

        File.WriteAllText(resolvedPath, content);
        Console.WriteLine($"{formatLabel} output saved to: {resolvedPath}");
    }
}
