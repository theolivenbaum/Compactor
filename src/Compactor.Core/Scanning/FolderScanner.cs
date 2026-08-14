using Compactor.Core.Configuration;
using Compactor.Core.Jobs;
using Compactor.Core.Persistence;
using Compactor.Core.Platform;

namespace Compactor.Core.Scanning;

/// <summary>Progress from an in-flight scan.</summary>
/// <param name="CurrentPath">The file just examined, relative to the root.</param>
/// <param name="Summary">Totals so far.</param>
public readonly record struct ScanProgress(string CurrentPath, FolderSummary Summary);

/// <summary>
/// Walks a folder and sorts every file into compressed, compressible, or skipped.
/// </summary>
/// <remarks>
/// Directories matching an exclusion are pruned rather than merely filtered, so a
/// scan of <c>C:\</c> does not descend into <c>C:\Windows</c> at all — that pruning
/// is the difference between a scan that finishes and one that does not.
/// </remarks>
public sealed class FolderScanner(GlobSet excludes, HashFilter? incompressible = null)
{
    /// <summary>
    /// Files at or below this size cannot benefit: WOF stores its own metadata, and
    /// NTFS may already hold the data in the MFT record.
    /// </summary>
    public const long MinimumCompressibleSize = 4096;

    private static readonly EnumerationOptions EnumerationOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        MatchType = MatchType.Simple,
    };

    private readonly GlobSet _excludes = excludes;
    private readonly HashFilter? _incompressible = incompressible;

    /// <summary>How often progress is reported, at most.</summary>
    public TimeSpan ProgressInterval { get; init; } = TimeSpan.FromMilliseconds(50);

    /// <summary>How on-disk size is measured. Overridden by tests.</summary>
    public PhysicalSize.Probe SizeProbe { get; init; } = PhysicalSize.Default;

    /// <summary>Paths the walk could not read, collected rather than thrown.</summary>
    public IReadOnlyList<string> Errors => _errors;

    private readonly List<string> _errors = [];

    /// <summary>
    /// Scans <paramref name="rootPath"/>. On cancellation the partial result is
    /// returned rather than discarded, so a stopped scan is still usable — the same
    /// bargain the Rust version struck by returning <c>Err(FolderInfo)</c>.
    /// </summary>
    /// <returns>What was found, and whether the walk ran to completion.</returns>
    public ScanResult Scan(
        string rootPath,
        IProgress<ScanProgress>? progress = null,
        PauseToken pause = default,
        CancellationToken cancellationToken = default)
    {
        var root = Path.GetFullPath(rootPath);
        var folder = new FolderInfo(root);

        _errors.Clear();
        _incompressible?.Load();

        var lastReport = TimeProvider.System.GetTimestamp();
        var completed = true;
        var examined = 0;

        foreach (var path in EnumerateFiles(root, cancellationToken))
        {
            // Checking every eighth file keeps the pause/cancel latency under a
            // millisecond without paying for two interlocked reads per file.
            if (++examined % 8 == 0)
            {
                pause.WaitWhilePaused(cancellationToken);

                if (cancellationToken.IsCancellationRequested)
                {
                    completed = false;
                    break;
                }
            }

            if (!TryClassify(root, path, out var kind, out var file))
            {
                continue;
            }

            folder.Push(kind, file);

            if (progress is not null
                && TimeProvider.System.GetElapsedTime(lastReport) >= ProgressInterval)
            {
                lastReport = TimeProvider.System.GetTimestamp();
                progress.Report(new ScanProgress(file.RelativePath, folder.Summary));
            }
        }

        progress?.Report(new ScanProgress(string.Empty, folder.Summary));

        return new ScanResult(folder, completed, _errors);
    }

    /// <summary>Runs <see cref="Scan"/> on the thread pool.</summary>
    public Task<ScanResult> ScanAsync(
        string rootPath,
        IProgress<ScanProgress>? progress = null,
        PauseToken pause = default,
        CancellationToken cancellationToken = default) =>
        Task.Run(
            () => Scan(rootPath, progress, pause, cancellationToken),
            CancellationToken.None);

    /// <summary>
    /// Depth-first walk that prunes excluded directories. Hand-rolled rather than
    /// <see cref="Directory.EnumerateFiles(string, string, EnumerationOptions)"/>
    /// so a matching directory can be skipped whole.
    /// </summary>
    private IEnumerable<string> EnumerateFiles(string root, CancellationToken cancellationToken)
    {
        var stack = new Stack<string>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                yield break;
            }

            var directory = stack.Pop();

            string[] subdirectories;
            try
            {
                subdirectories = Directory.GetDirectories(directory, "*", EnumerationOptions);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _errors.Add($"{directory}: {e.Message}");
                continue;
            }

            foreach (var subdirectory in subdirectories)
            {
                // Prune here: an excluded directory is never opened.
                if (!_excludes.IsMatch(subdirectory))
                {
                    stack.Push(subdirectory);
                }
            }

            string[] files;
            try
            {
                files = Directory.GetFiles(directory, "*", EnumerationOptions);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _errors.Add($"{directory}: {e.Message}");
                continue;
            }

            foreach (var file in files)
            {
                yield return file;
            }
        }
    }

    /// <summary>Measures one file and decides which bucket it belongs in.</summary>
    private bool TryClassify(string root, string path, out FileKind kind, out ScannedFile file)
    {
        kind = FileKind.Skipped;
        file = default;

        FileInfo info;
        try
        {
            info = new FileInfo(path);
            if (!info.Exists)
            {
                return false;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _errors.Add($"{path}: {e.Message}");
            return false;
        }

        long logical;
        FileAttributes attributes;
        try
        {
            logical = info.Length;
            attributes = info.Attributes;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _errors.Add($"{path}: {e.Message}");
            return false;
        }

        var physical = SizeProbe(path, logical);

        // A physical size above the logical one is just allocation slack; treating
        // logical as the ceiling keeps the arithmetic honest and stops a folder
        // from reporting negative savings.
        file = new ScannedFile(
            Path.GetRelativePath(root, path),
            Math.Max(logical, physical),
            physical);

        if (physical < file.LogicalSize)
        {
            kind = FileKind.Compressed;
            return true;
        }

        kind = IsSkippable(path, file.LogicalSize, attributes) ? FileKind.Skipped : FileKind.Compressible;
        return true;
    }

    private bool IsSkippable(string path, long logicalSize, FileAttributes attributes)
    {
        if (logicalSize <= MinimumCompressibleSize)
        {
            return true;
        }

        // ReadOnly is in here because the original had it: compacting a file you
        // are not expected to modify is usually fine, but Windows Update and
        // installers care, and the cost of being wrong outweighs the savings.
        const FileAttributes Disqualifying =
            FileAttributes.ReadOnly
            | FileAttributes.System
            | FileAttributes.Temporary
            | FileAttributes.Compressed
            | FileAttributes.Encrypted
            | FileAttributes.SparseFile
            | FileAttributes.ReparsePoint
            | FileAttributes.Offline;

        if ((attributes & Disqualifying) != 0)
        {
            return true;
        }

        if (_incompressible?.Contains(path) == true)
        {
            return true;
        }

        return _excludes.IsMatch(path);
    }
}

/// <summary>What a scan produced.</summary>
/// <param name="Folder">The classified files.</param>
/// <param name="Completed">False when the scan was cancelled part-way.</param>
/// <param name="Errors">Paths that could not be read.</param>
public sealed record ScanResult(FolderInfo Folder, bool Completed, IReadOnlyList<string> Errors);
