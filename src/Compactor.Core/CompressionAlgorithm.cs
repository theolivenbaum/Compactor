namespace Compactor.Core;

/// <summary>
/// The WOF (Windows Overlay Filesystem) file-provider compression algorithms
/// exposed by Windows 10 and later, as understood by <c>compact.exe /EXE:…</c>.
/// </summary>
/// <remarks>
/// The numeric values are the <c>FILE_PROVIDER_COMPRESSION_*</c> constants and
/// are written verbatim into <c>FILE_PROVIDER_EXTERNAL_INFO_V1.Algorithm</c>,
/// so they must not be renumbered.
/// </remarks>
public enum CompressionAlgorithm
{
    /// <summary>XPRESS with a 4 KiB block size. Fastest, weakest.</summary>
    Xpress4k = 0,

    /// <summary>LZX. Slowest, strongest.</summary>
    Lzx = 1,

    /// <summary>XPRESS with an 8 KiB block size. The default.</summary>
    Xpress8k = 2,

    /// <summary>XPRESS with a 16 KiB block size.</summary>
    Xpress16k = 3,
}

/// <summary>Parsing and display helpers for <see cref="CompressionAlgorithm"/>.</summary>
public static class CompressionAlgorithmExtensions
{
    /// <summary>The algorithm Compactor uses when none was configured.</summary>
    public const CompressionAlgorithm Default = CompressionAlgorithm.Xpress8k;

    /// <summary>Every algorithm, in the order the UI presents them.</summary>
    public static readonly CompressionAlgorithm[] All =
    [
        CompressionAlgorithm.Xpress4k,
        CompressionAlgorithm.Xpress8k,
        CompressionAlgorithm.Xpress16k,
        CompressionAlgorithm.Lzx,
    ];

    /// <summary>
    /// Renders the algorithm in the uppercase form used by <c>compact.exe</c>,
    /// the configuration file, and the CLI.
    /// </summary>
    public static string ToDisplayString(this CompressionAlgorithm algorithm) => algorithm switch
    {
        CompressionAlgorithm.Xpress4k => "XPRESS4K",
        CompressionAlgorithm.Xpress8k => "XPRESS8K",
        CompressionAlgorithm.Xpress16k => "XPRESS16K",
        CompressionAlgorithm.Lzx => "LZX",
        _ => throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, null),
    };

    /// <summary>Parses a name such as <c>xpress8k</c> or <c>LZX</c>.</summary>
    public static bool TryParse(string? value, out CompressionAlgorithm algorithm)
    {
        switch (value?.Trim().ToUpperInvariant())
        {
            case "XPRESS4K":
                algorithm = CompressionAlgorithm.Xpress4k;
                return true;
            case "XPRESS8K":
                algorithm = CompressionAlgorithm.Xpress8k;
                return true;
            case "XPRESS16K":
                algorithm = CompressionAlgorithm.Xpress16k;
                return true;
            case "LZX":
                algorithm = CompressionAlgorithm.Lzx;
                return true;
            default:
                algorithm = Default;
                return false;
        }
    }

    /// <summary>Parses a name, falling back to <see cref="Default"/>.</summary>
    public static CompressionAlgorithm ParseOrDefault(string? value) =>
        TryParse(value, out var algorithm) ? algorithm : Default;
}
