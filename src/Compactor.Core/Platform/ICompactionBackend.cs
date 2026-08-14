using System.Runtime.InteropServices;

namespace Compactor.Core.Platform;

/// <summary>The outcome of asking the platform to compact a single file.</summary>
public enum CompactionOutcome
{
    /// <summary>The file is now compressed.</summary>
    Compressed,

    /// <summary>
    /// The platform declined because compression would not have saved anything.
    /// The path belongs in the incompressible cache.
    /// </summary>
    NotBeneficial,

    /// <summary>The file is now uncompressed.</summary>
    Expanded,
}

/// <summary>
/// The filesystem-compression operations Compactor needs, separated from the rest
/// of the tool so that everything above it — scanning, estimation, the TUI —
/// builds and runs on any platform .NET supports.
/// </summary>
public interface ICompactionBackend
{
    /// <summary>Whether this backend can actually compact anything.</summary>
    bool IsSupported { get; }

    /// <summary>
    /// A one-line explanation of why <see cref="IsSupported"/> is <c>false</c>,
    /// suitable for showing the user. <c>null</c> when supported.
    /// </summary>
    string? UnsupportedReason { get; }

    /// <summary>Whether the volume holding <paramref name="path"/> supports compaction.</summary>
    bool SupportsPath(string path);

    /// <summary>
    /// Reports the algorithm currently backing <paramref name="path"/>, or
    /// <c>null</c> when the file is not externally backed.
    /// </summary>
    CompressionAlgorithm? DetectCompression(string path);

    /// <summary>
    /// Compacts the file behind <paramref name="handle"/> with
    /// <paramref name="algorithm"/>.
    /// </summary>
    /// <exception cref="IOException">The platform reported a real failure.</exception>
    CompactionOutcome Compress(SafeHandle handle, CompressionAlgorithm algorithm);

    /// <summary>Removes external backing from the file behind <paramref name="handle"/>.</summary>
    /// <exception cref="IOException">The platform reported a real failure.</exception>
    CompactionOutcome Expand(SafeHandle handle);
}
