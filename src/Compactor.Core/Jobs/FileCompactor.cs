using System.Runtime.InteropServices;
using Compactor.Core.Estimation;
using Compactor.Core.Platform;

namespace Compactor.Core.Jobs;

/// <summary>What happened to one file.</summary>
public enum FileResult
{
    /// <summary>Compacted successfully.</summary>
    Compressed,

    /// <summary>Skipped — the estimator or Windows judged it not worth compressing.</summary>
    Incompressible,

    /// <summary>Expanded successfully.</summary>
    Expanded,

    /// <summary>Failed. See the accompanying error.</summary>
    Failed,
}

/// <summary>The outcome of one file operation.</summary>
/// <param name="Result">What happened.</param>
/// <param name="Error">The failure, when <see cref="FileResult.Failed"/>.</param>
public readonly record struct FileOutcome(FileResult Result, Exception? Error = null)
{
    /// <summary>A short description suitable for a status line.</summary>
    public string Describe() => Result switch
    {
        FileResult.Compressed => "compressed",
        FileResult.Incompressible => "incompressible",
        FileResult.Expanded => "expanded",
        FileResult.Failed => Error?.Message ?? "failed",
        _ => Result.ToString(),
    };
}

/// <summary>
/// Compacts or expands a single file: open it, lock it, estimate, ask the
/// platform, then put the timestamps back.
/// </summary>
/// <remarks>
/// The locking matters. Compaction rewrites a file's backing store, and the one
/// report of corruption against the original Rust build involved a live SQLite
/// database; taking an exclusive lock first means an application with the file
/// open blocks us rather than us racing it.
/// </remarks>
public sealed class FileCompactor(
    ICompactionBackend? backend = null,
    Compresstimator? estimator = null)
{
    /// <summary>
    /// Files estimated to compress to at least this fraction of their size are
    /// left alone. Matches the Rust original's threshold.
    /// </summary>
    public const double CompressibilityThreshold = 0.95;

    private readonly ICompactionBackend _backend = backend ?? CompactionBackend.Current;
    private readonly Compresstimator _estimator = estimator ?? new Compresstimator();

    /// <summary>Whether to run the compressibility estimate before compacting.</summary>
    public bool UseEstimator { get; init; } = true;

    /// <summary>Whether to restore access and write times afterwards.</summary>
    public bool PreserveTimestamps { get; init; } = true;

    /// <summary>Compacts <paramref name="path"/> with <paramref name="algorithm"/>.</summary>
    public FileOutcome Compress(string path, CompressionAlgorithm algorithm) =>
        Run(path, algorithm);

    /// <summary>Removes compaction from <paramref name="path"/>.</summary>
    public FileOutcome Expand(string path) => Run(path, algorithm: null);

    private FileOutcome Run(string path, CompressionAlgorithm? algorithm)
    {
        try
        {
            var info = new FileInfo(path);
            var lastWrite = info.LastWriteTimeUtc;
            var lastAccess = info.LastAccessTimeUtc;
            var length = info.Length;

            // FileShare.None is the exclusive lock: it is the open that fails if
            // anything else holds the file, which is exactly what we want.
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 0,
                FileOptions.None);

            var outcome = algorithm is { } target
                ? CompressLocked(stream, length, target)
                : ExpandLocked(stream);

            if (PreserveTimestamps)
            {
                RestoreTimestamps(stream, lastWrite, lastAccess);
            }

            return outcome;
        }
        catch (Exception e) when (e is IOException
                                     or UnauthorizedAccessException
                                     or PlatformNotSupportedException
                                     or NotSupportedException)
        {
            return new FileOutcome(FileResult.Failed, e);
        }
    }

    private FileOutcome CompressLocked(FileStream stream, long length, CompressionAlgorithm algorithm)
    {
        if (UseEstimator && _estimator.Estimate(stream, length) >= CompressibilityThreshold)
        {
            return new FileOutcome(FileResult.Incompressible);
        }

        var outcome = _backend.Compress(SafeHandleOf(stream), algorithm);

        return new FileOutcome(outcome == CompactionOutcome.NotBeneficial
            ? FileResult.Incompressible
            : FileResult.Compressed);
    }

    private FileOutcome ExpandLocked(FileStream stream)
    {
        _backend.Expand(SafeHandleOf(stream));
        return new FileOutcome(FileResult.Expanded);
    }

    private static SafeHandle SafeHandleOf(FileStream stream) => stream.SafeFileHandle;

    /// <summary>
    /// Puts the timestamps back. Compaction rewrites the file's data, which bumps
    /// the modification time and makes backup tools think it changed.
    /// </summary>
    private static void RestoreTimestamps(FileStream stream, DateTime lastWrite, DateTime lastAccess)
    {
        try
        {
            File.SetLastWriteTimeUtc(stream.SafeFileHandle, lastWrite);
            File.SetLastAccessTimeUtc(stream.SafeFileHandle, lastAccess);
        }
        catch (Exception e) when (e is IOException
                                     or UnauthorizedAccessException
                                     or PlatformNotSupportedException
                                     or ArgumentOutOfRangeException)
        {
            // Cosmetic. Never fail an otherwise-successful compaction over it.
        }
    }
}
