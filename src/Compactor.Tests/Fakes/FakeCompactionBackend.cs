using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Compactor.Core;
using Compactor.Core.Platform;

namespace Compactor.Tests.Fakes;

/// <summary>
/// A compaction backend that records what it was asked to do instead of touching
/// the filesystem, so the scanner and the engine can be exercised on any platform.
/// </summary>
internal sealed class FakeCompactionBackend : ICompactionBackend
{
    private readonly ConcurrentQueue<CompactionOutcome> _scripted = new();

    /// <inheritdoc />
    public bool IsSupported { get; init; } = true;

    /// <inheritdoc />
    public string? UnsupportedReason { get; init; }

    /// <summary>Files handed to <see cref="Compress"/>, in order.</summary>
    public ConcurrentBag<CompressionAlgorithm> CompressCalls { get; } = [];

    /// <summary>How many times <see cref="Expand"/> was called.</summary>
    public int ExpandCalls => _expandCalls;

    private int _expandCalls;

    /// <summary>Thrown by the next call, if set.</summary>
    public Func<Exception>? ThrowOnCompress { get; init; }

    /// <summary>
    /// Queues an outcome for a later <see cref="Compress"/>. Unqueued calls return
    /// <see cref="CompactionOutcome.Compressed"/>.
    /// </summary>
    public FakeCompactionBackend Script(params CompactionOutcome[] outcomes)
    {
        foreach (var outcome in outcomes)
        {
            _scripted.Enqueue(outcome);
        }

        return this;
    }

    /// <inheritdoc />
    public bool SupportsPath(string path) => IsSupported;

    /// <inheritdoc />
    public CompressionAlgorithm? DetectCompression(string path) => null;

    /// <inheritdoc />
    public CompactionOutcome Compress(SafeHandle handle, CompressionAlgorithm algorithm)
    {
        if (ThrowOnCompress is { } factory)
        {
            throw factory();
        }

        CompressCalls.Add(algorithm);

        return _scripted.TryDequeue(out var scripted) ? scripted : CompactionOutcome.Compressed;
    }

    /// <inheritdoc />
    public CompactionOutcome Expand(SafeHandle handle)
    {
        Interlocked.Increment(ref _expandCalls);
        return CompactionOutcome.Expanded;
    }
}
