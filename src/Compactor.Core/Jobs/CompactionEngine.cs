using Compactor.Core.Persistence;
using Compactor.Core.Platform;
using Compactor.Core.Scanning;

namespace Compactor.Core.Jobs;

/// <summary>Which operation is running.</summary>
public enum CompactionPhase
{
    /// <summary>Compacting files.</summary>
    Compressing,

    /// <summary>Expanding files.</summary>
    Expanding,
}

/// <summary>Progress from an in-flight compaction.</summary>
/// <param name="Phase">Compacting or expanding.</param>
/// <param name="CurrentPath">The file being worked on, relative to the root.</param>
/// <param name="Done">Files finished.</param>
/// <param name="Total">Files queued when the run started.</param>
/// <param name="Summary">The folder's totals as they now stand.</param>
/// <param name="LastError">The most recent failure, if any.</param>
public readonly record struct CompactionProgress(
    CompactionPhase Phase,
    string CurrentPath,
    int Done,
    int Total,
    FolderSummary Summary,
    string? LastError = null)
{
    /// <summary>Completion between 0 and 1, or <c>null</c> when there is nothing to do.</summary>
    public double? Fraction => Total == 0 ? null : Math.Clamp((double)Done / Total, 0, 1);
}

/// <summary>What a compaction run achieved.</summary>
/// <param name="Phase">Which operation ran.</param>
/// <param name="Processed">Files the platform was asked about.</param>
/// <param name="Succeeded">Files actually compacted or expanded.</param>
/// <param name="Incompressible">Files declined as not worth compressing.</param>
/// <param name="Failed">Files that errored.</param>
/// <param name="PhysicalSizeBefore">On-disk total before the run.</param>
/// <param name="PhysicalSizeAfter">On-disk total after the run.</param>
/// <param name="Elapsed">Wall-clock duration.</param>
/// <param name="Completed">False when the run was stopped part-way.</param>
/// <param name="Errors">Per-file failures, as messages.</param>
public sealed record CompactionResult(
    CompactionPhase Phase,
    int Processed,
    int Succeeded,
    int Incompressible,
    int Failed,
    long PhysicalSizeBefore,
    long PhysicalSizeAfter,
    TimeSpan Elapsed,
    bool Completed,
    IReadOnlyList<string> Errors)
{
    /// <summary>
    /// Disk reclaimed. Negative for an expand run, which is the point of expanding.
    /// </summary>
    public long Saved => PhysicalSizeBefore - PhysicalSizeAfter;
}

/// <summary>
/// Drives a whole folder through compaction or expansion, moving files between
/// <see cref="FolderInfo"/>'s buckets as it goes and reporting progress.
/// </summary>
/// <remarks>
/// The Rust version wired a producer thread to a worker thread over two bounded
/// channels and hand-rolled its own pause/stop protocol inside the loop. This
/// does the same job with a cancellation token, a pause token, and — optionally —
/// more than one file in flight, which is the "multithreaded compaction for SSDs"
/// item from the original's wishlist.
/// </remarks>
public sealed class CompactionEngine(
    ICompactionBackend? backend = null,
    HashFilter? incompressible = null)
{
    private readonly ICompactionBackend _backend = backend ?? CompactionBackend.Current;
    private readonly HashFilter? _incompressible = incompressible;
    private readonly Lock _gate = new();

    /// <summary>How often progress is reported, at most.</summary>
    public TimeSpan ProgressInterval { get; init; } = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// How many files to work on at once. One by one is the default: compaction is
    /// disk-bound, and on spinning media parallelism makes it slower. Raise it for
    /// an SSD.
    /// </summary>
    public int Parallelism { get; init; } = 1;

    /// <summary>How often to flush the incompressible-path cache mid-run.</summary>
    public TimeSpan CacheFlushInterval { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Whether to estimate compressibility before asking the platform.</summary>
    public bool UseEstimator { get; init; } = true;

    /// <summary>How on-disk size is re-measured after a file changes. Overridden by tests.</summary>
    public PhysicalSize.Probe SizeProbe { get; init; } = PhysicalSize.Default;

    /// <summary>Compacts every file in <paramref name="folder"/>'s compressible bucket.</summary>
    public Task<CompactionResult> CompressAsync(
        FolderInfo folder,
        CompressionAlgorithm algorithm,
        IProgress<CompactionProgress>? progress = null,
        PauseToken pause = default,
        CancellationToken cancellationToken = default) =>
        Task.Run(
            () => Run(folder, CompactionPhase.Compressing, algorithm, progress, pause, cancellationToken),
            CancellationToken.None);

    /// <summary>Expands every file in <paramref name="folder"/>'s compressed bucket.</summary>
    public Task<CompactionResult> ExpandAsync(
        FolderInfo folder,
        IProgress<CompactionProgress>? progress = null,
        PauseToken pause = default,
        CancellationToken cancellationToken = default) =>
        Task.Run(
            () => Run(folder, CompactionPhase.Expanding, algorithm: null, progress, pause, cancellationToken),
            CancellationToken.None);

    private CompactionResult Run(
        FolderInfo folder,
        CompactionPhase phase,
        CompressionAlgorithm? algorithm,
        IProgress<CompactionProgress>? progress,
        PauseToken pause,
        CancellationToken cancellationToken)
    {
        if (!_backend.IsSupported)
        {
            throw new PlatformNotSupportedException(
                _backend.UnsupportedReason ?? "Filesystem compaction is not available here.");
        }

        var sourceKind = phase == CompactionPhase.Compressing
            ? FileKind.Compressible
            : FileKind.Compressed;

        // Measured before draining: popping a file subtracts it from the folder's
        // totals, so reading this afterwards would leave the queued files out and
        // report the savings inverted.
        var physicalBefore = folder.PhysicalSize;

        // Drain the source bucket up front. Taking a snapshot is what lets several
        // files be in flight without the queue mutating underneath the workers.
        var queue = new List<ScannedFile>(folder.Count(sourceKind));
        while (folder.TryPop(sourceKind, out var file))
        {
            queue.Add(file);
        }

        var compactor = new FileCompactor(_backend) { UseEstimator = UseEstimator };
        var startTimestamp = TimeProvider.System.GetTimestamp();

        _incompressible?.Load();

        var state = new RunState(phase, queue.Count, progress, ProgressInterval);

        // Tracked per index rather than by a count, because with Parallelism > 1
        // the files that got done are not necessarily a contiguous prefix.
        var consumed = new bool[queue.Count];
        var lastFlush = TimeProvider.System.GetTimestamp();

        try
        {
            if (Parallelism <= 1)
            {
                for (var i = 0; i < queue.Count; i++)
                {
                    if (!Step(folder, compactor, algorithm, queue[i], state, pause, cancellationToken))
                    {
                        break;
                    }

                    consumed[i] = true;

                    if (TimeProvider.System.GetElapsedTime(lastFlush) >= CacheFlushInterval)
                    {
                        lastFlush = TimeProvider.System.GetTimestamp();
                        _incompressible?.Save();
                    }
                }
            }
            else
            {
                var options = new ParallelOptions
                {
                    MaxDegreeOfParallelism = Parallelism,
                    CancellationToken = CancellationToken.None,
                };

                Parallel.For(0, queue.Count, options, (i, loop) =>
                {
                    if (Step(folder, compactor, algorithm, queue[i], state, pause, cancellationToken))
                    {
                        consumed[i] = true;
                    }
                    else
                    {
                        loop.Stop();
                    }
                });
            }
        }
        finally
        {
            _incompressible?.Save();
        }

        // Anything the loop never reached goes back where it came from, so a
        // stopped run can be resumed by starting another.
        var completed = true;
        lock (_gate)
        {
            for (var i = 0; i < queue.Count; i++)
            {
                if (consumed[i])
                {
                    continue;
                }

                completed = false;
                folder.Push(sourceKind, queue[i]);
            }
        }

        var elapsed = TimeProvider.System.GetElapsedTime(startTimestamp);
        progress?.Report(state.Snapshot(string.Empty, folder.Summary));

        return new CompactionResult(
            phase,
            state.Done,
            state.Succeeded,
            state.Incompressible,
            state.Failed,
            physicalBefore,
            folder.PhysicalSize,
            elapsed,
            completed,
            state.Errors);
    }

    /// <summary>
    /// Handles one file. Returns false when the run should stop, in which case this
    /// file has not been consumed.
    /// </summary>
    private bool Step(
        FolderInfo folder,
        FileCompactor compactor,
        CompressionAlgorithm? algorithm,
        ScannedFile file,
        RunState state,
        PauseToken pause,
        CancellationToken cancellationToken)
    {
        try
        {
            pause.WaitWhilePaused(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        var fullPath = folder.FullPath(file);
        state.Report(file.RelativePath, folder.Summary);

        var outcome = algorithm is { } target
            ? compactor.Compress(fullPath, target)
            : compactor.Expand(fullPath);

        var (destination, updated) = Resolve(file, fullPath, outcome, algorithm is not null);

        lock (_gate)
        {
            folder.Push(destination, updated);
        }

        state.Record(outcome, file.RelativePath);
        state.Report(file.RelativePath, folder.Summary);

        return true;
    }

    /// <summary>Decides which bucket a file lands in, and re-measures it if it moved.</summary>
    private (FileKind Kind, ScannedFile File) Resolve(
        ScannedFile file,
        string fullPath,
        FileOutcome outcome,
        bool compressing)
    {
        switch (outcome.Result)
        {
            case FileResult.Compressed:
            {
                var physical = SizeProbe(fullPath, file.LogicalSize);

                // Windows can report success and change nothing. Trust the measured
                // size over the return code, and remember the file so the next run
                // does not retry it.
                if (physical >= file.LogicalSize)
                {
                    _incompressible?.Insert(fullPath);
                    return (FileKind.Skipped, file with { PhysicalSize = file.LogicalSize });
                }

                return (FileKind.Compressed, file with { PhysicalSize = physical });
            }

            case FileResult.Incompressible:
                _incompressible?.Insert(fullPath);
                return (FileKind.Skipped, file);

            case FileResult.Expanded:
                return (FileKind.Compressible, file with { PhysicalSize = file.LogicalSize });

            default:
                // A failure leaves the file wherever it physically is; put it in
                // Skipped so a retry does not immediately hit the same error.
                return (FileKind.Skipped, compressing
                    ? file
                    : file with { PhysicalSize = SizeProbe(fullPath, file.LogicalSize) });
        }
    }

    /// <summary>Mutable counters for one run, shared across workers.</summary>
    private sealed class RunState(
        CompactionPhase phase,
        int total,
        IProgress<CompactionProgress>? progress,
        TimeSpan progressInterval)
    {
        private readonly List<string> _errors = [];
        private readonly Lock _gate = new();
        private long _lastReport = TimeProvider.System.GetTimestamp();

        private int _done;
        private int _succeeded;
        private int _incompressible;
        private int _failed;

        public int Done => Volatile.Read(ref _done);

        public int Succeeded => Volatile.Read(ref _succeeded);

        public int Incompressible => Volatile.Read(ref _incompressible);

        public int Failed => Volatile.Read(ref _failed);

        public IReadOnlyList<string> Errors
        {
            get
            {
                lock (_gate)
                {
                    return _errors.ToArray();
                }
            }
        }

        public string? LastError { get; private set; }

        public void Record(FileOutcome outcome, string relativePath)
        {
            Interlocked.Increment(ref _done);

            switch (outcome.Result)
            {
                case FileResult.Compressed:
                case FileResult.Expanded:
                    Interlocked.Increment(ref _succeeded);
                    break;

                case FileResult.Incompressible:
                    Interlocked.Increment(ref _incompressible);
                    break;

                case FileResult.Failed:
                    Interlocked.Increment(ref _failed);
                    var message = $"{relativePath}: {outcome.Describe()}";
                    LastError = message;

                    lock (_gate)
                    {
                        // Keep the log bounded: a folder where everything fails
                        // should not exhaust memory reporting it.
                        if (_errors.Count < 1000)
                        {
                            _errors.Add(message);
                        }
                    }

                    break;
            }
        }

        public void Report(string relativePath, FolderSummary summary)
        {
            if (progress is null)
            {
                return;
            }

            var now = TimeProvider.System.GetTimestamp();
            if (TimeProvider.System.GetElapsedTime(Volatile.Read(ref _lastReport)) < progressInterval)
            {
                return;
            }

            Volatile.Write(ref _lastReport, now);
            progress.Report(Snapshot(relativePath, summary));
        }

        public CompactionProgress Snapshot(string relativePath, FolderSummary summary) =>
            new(phase, relativePath, Done, total, summary, LastError);
    }
}
