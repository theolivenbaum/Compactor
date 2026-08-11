using System.Runtime.InteropServices;

namespace Compactor.Core.Platform;

/// <summary>
/// The backend used where filesystem compaction is not available. Scanning,
/// estimation, reporting, and the whole TUI still work; anything that would
/// modify a file refuses loudly rather than pretending to succeed.
/// </summary>
public sealed class UnsupportedCompactionBackend(string reason) : ICompactionBackend
{
    /// <inheritdoc />
    public bool IsSupported => false;

    /// <inheritdoc />
    public string? UnsupportedReason { get; } = reason;

    /// <inheritdoc />
    public bool SupportsPath(string path) => false;

    /// <inheritdoc />
    public CompressionAlgorithm? DetectCompression(string path) => null;

    /// <inheritdoc />
    public CompactionOutcome Compress(SafeHandle handle, CompressionAlgorithm algorithm) =>
        throw new PlatformNotSupportedException(UnsupportedReason);

    /// <inheritdoc />
    public CompactionOutcome Expand(SafeHandle handle) =>
        throw new PlatformNotSupportedException(UnsupportedReason);
}
