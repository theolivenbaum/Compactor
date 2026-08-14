using Compactor.Core;
using Compactor.Core.Jobs;
using Compactor.Core.Scanning;

namespace Compactor.Cli.Commands;

/// <summary>Exit codes the CLI returns.</summary>
public static class ExitCodes
{
    /// <summary>Everything worked.</summary>
    public const int Success = 0;

    /// <summary>The request was malformed or the target does not exist.</summary>
    public const int UsageError = 1;

    /// <summary>Compaction is not available on this machine.</summary>
    public const int Unsupported = 2;

    /// <summary>Work ran but some files failed.</summary>
    public const int PartialFailure = 3;

    /// <summary>The user interrupted it.</summary>
    public const int Interrupted = 130;
}

/// <summary>
/// The headless commands: <c>analyse</c>, <c>compress</c>, and <c>expand</c>.
/// </summary>
/// <remarks>
/// These are the reason this is a <c>dotnet tool</c> rather than only a TUI: the
/// original was a GUI you had to sit in front of, and "compact my build output
/// after CI" was impossible without driving <c>compact.exe</c> yourself.
/// </remarks>
public static class FolderCommands
{
    /// <summary>Scans a folder and prints what it found, changing nothing.</summary>
    public static async Task<int> AnalyseAsync(
        CompactorSession session,
        string path,
        CommonOptions options,
        CancellationToken cancellationToken)
    {
        if (!TryResolveFolder(path, out var root, out var error))
        {
            ConsoleReporter.Error(error);
            return ExitCodes.UsageError;
        }

        var reporter = new ConsoleReporter(options.UseDecimalSizes, options.Quiet);

        if (!TryBuildExcludes(session, out var excludes, out var globError))
        {
            ConsoleReporter.Error(globError);
            return ExitCodes.UsageError;
        }

        var scanner = new FolderScanner(excludes, session.Incompressible);
        var result = await scanner.ScanAsync(root, reporter.ScanProgress, cancellationToken: cancellationToken);

        reporter.ClearStatus();
        reporter.PrintSummary(result.Folder.RootPath, result.Folder.Summary);
        ReportScanErrors(reporter, result, options);

        if (!result.Completed)
        {
            reporter.Line("Scan interrupted; the figures above are partial.");
            return ExitCodes.Interrupted;
        }

        if (options.Verbose)
        {
            reporter.Line();
            reporter.Line("Compressible files:");
            foreach (var file in result.Folder.Files(FileKind.Compressible))
            {
                reporter.Line($"  {SizeFormatter.Format(file.LogicalSize, options.UseDecimalSizes),12}  "
                            + file.RelativePath);
            }
        }

        return ExitCodes.Success;
    }

    /// <summary>Scans then compacts a folder.</summary>
    public static Task<int> CompressAsync(
        CompactorSession session,
        string path,
        CompressOptions options,
        CancellationToken cancellationToken) =>
        RunAsync(session, path, CompactionPhase.Compressing, options, cancellationToken);

    /// <summary>Scans then removes compaction from a folder.</summary>
    public static Task<int> ExpandAsync(
        CompactorSession session,
        string path,
        CompressOptions options,
        CancellationToken cancellationToken) =>
        RunAsync(session, path, CompactionPhase.Expanding, options, cancellationToken);

    private static async Task<int> RunAsync(
        CompactorSession session,
        string path,
        CompactionPhase phase,
        CompressOptions options,
        CancellationToken cancellationToken)
    {
        if (!TryResolveFolder(path, out var root, out var pathError))
        {
            ConsoleReporter.Error(pathError);
            return ExitCodes.UsageError;
        }

        var reporter = new ConsoleReporter(options.UseDecimalSizes, options.Quiet);

        if (!session.Backend.IsSupported && !options.DryRun)
        {
            ConsoleReporter.Error(session.Backend.UnsupportedReason
                ?? "Filesystem compaction is not available on this platform.");
            ConsoleReporter.Error("Use 'compactor analyse' to inspect a folder without modifying it.");
            return ExitCodes.Unsupported;
        }

        if (!TryBuildExcludes(session, out var excludes, out var globError))
        {
            ConsoleReporter.Error(globError);
            return ExitCodes.UsageError;
        }

        var scanner = new FolderScanner(excludes, session.Incompressible);
        var scan = await scanner.ScanAsync(root, reporter.ScanProgress, cancellationToken: cancellationToken);

        reporter.ClearStatus();
        reporter.PrintSummary(scan.Folder.RootPath, scan.Folder.Summary);
        ReportScanErrors(reporter, scan, options);

        if (!scan.Completed)
        {
            return ExitCodes.Interrupted;
        }

        var sourceKind = phase == CompactionPhase.Compressing
            ? FileKind.Compressible
            : FileKind.Compressed;
        var pending = scan.Folder.Count(sourceKind);

        if (pending == 0)
        {
            reporter.Line(phase == CompactionPhase.Compressing
                ? "Nothing to compact."
                : "Nothing to expand.");
            return ExitCodes.Success;
        }

        if (options.DryRun)
        {
            var group = phase == CompactionPhase.Compressing
                ? scan.Folder.Summary.Compressible
                : scan.Folder.Summary.Compressed;

            reporter.Line();
            reporter.Line($"Dry run: would {(phase == CompactionPhase.Compressing ? "compact" : "expand")} "
                        + $"{pending:N0} files totalling "
                        + $"{SizeFormatter.Format(group.LogicalSize, options.UseDecimalSizes)}.");
            return ExitCodes.Success;
        }

        var algorithm = options.Algorithm ?? session.Config.Current.Compression;
        var engine = new CompactionEngine(session.Backend, session.Incompressible)
        {
            Parallelism = options.Parallelism,
            UseEstimator = !options.NoEstimate,
        };

        reporter.Line();

        CompactionResult result;
        try
        {
            result = phase == CompactionPhase.Compressing
                ? await engine.CompressAsync(
                    scan.Folder, algorithm, reporter.CompactionProgress,
                    cancellationToken: cancellationToken)
                : await engine.ExpandAsync(
                    scan.Folder, reporter.CompactionProgress,
                    cancellationToken: cancellationToken);
        }
        catch (PlatformNotSupportedException e)
        {
            reporter.ClearStatus();
            ConsoleReporter.Error(e.Message);
            return ExitCodes.Unsupported;
        }

        reporter.ClearStatus();
        PrintResult(reporter, result, options.UseDecimalSizes);
        reporter.PrintSummary(scan.Folder.RootPath, scan.Folder.Summary);

        if (result.Errors.Count > 0)
        {
            reporter.Line();
            reporter.Line($"{result.Errors.Count:N0} file(s) failed:");
            foreach (var message in result.Errors.Take(options.Verbose ? int.MaxValue : 10))
            {
                reporter.Line($"  {message}");
            }

            if (!options.Verbose && result.Errors.Count > 10)
            {
                reporter.Line($"  ... and {result.Errors.Count - 10:N0} more (pass --verbose to see them).");
            }
        }

        if (!result.Completed)
        {
            return ExitCodes.Interrupted;
        }

        return result.Failed > 0 ? ExitCodes.PartialFailure : ExitCodes.Success;
    }

    private static void PrintResult(ConsoleReporter reporter, CompactionResult result, bool useDecimal)
    {
        var verb = result.Phase == CompactionPhase.Compressing ? "Compacted" : "Expanded";
        var saved = result.Saved;

        reporter.Line();
        reporter.Line($"{verb} {result.Succeeded:N0} of {result.Processed:N0} files in "
                    + SizeFormatter.FormatDuration(result.Elapsed) + ".");

        if (result.Incompressible > 0)
        {
            reporter.Line($"{result.Incompressible:N0} file(s) were not worth compressing "
                        + "and have been remembered for next time.");
        }

        reporter.Line(saved >= 0
            ? $"Reclaimed {SizeFormatter.Format(saved, useDecimal)}."
            : $"Gave back {SizeFormatter.Format(-saved, useDecimal)}.");

        if (!result.Completed)
        {
            reporter.Line("Stopped early; the remaining files were left untouched.");
        }
    }

    private static void ReportScanErrors(
        ConsoleReporter reporter,
        ScanResult scan,
        CommonOptions options)
    {
        if (scan.Errors.Count == 0)
        {
            return;
        }

        reporter.Line();
        reporter.Line($"{scan.Errors.Count:N0} path(s) could not be read "
                    + "(usually permissions; try an elevated shell).");

        if (options.Verbose)
        {
            foreach (var message in scan.Errors)
            {
                reporter.Line($"  {message}");
            }
        }
    }

    private static bool TryResolveFolder(string path, out string root, out string error)
    {
        try
        {
            root = Path.GetFullPath(path);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            root = path;
            error = $"'{path}' is not a usable path: {e.Message}";
            return false;
        }

        if (!Directory.Exists(root))
        {
            error = File.Exists(root)
                ? $"'{root}' is a file. Compactor works on folders."
                : $"'{root}' does not exist.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryBuildExcludes(
        CompactorSession session,
        out Core.Configuration.GlobSet excludes,
        out string error)
    {
        if (session.Config.Current.TryBuildExcludes(out var built, out var reason))
        {
            excludes = built!;
            error = string.Empty;
            return true;
        }

        excludes = Core.Configuration.GlobSet.Empty;
        error = $"The exclusion list in {session.Config.Path ?? "the configuration"} "
              + $"is invalid: {reason}";
        return false;
    }
}
