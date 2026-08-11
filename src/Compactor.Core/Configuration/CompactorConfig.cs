using System.Text.Json.Serialization;

namespace Compactor.Core.Configuration;

/// <summary>Compactor's persisted user settings.</summary>
public sealed record CompactorConfig
{
    // Declared before Default: static initialisers run in source order, and
    // Default's `new()` reads DefaultExcludes through the Excludes initialiser.

    /// <summary>
    /// The out-of-the-box exclusion list: system locations that must not be
    /// touched, plus file types that are already compressed and would only waste
    /// time.
    /// </summary>
    public static IReadOnlyList<string> DefaultExcludes { get; } =
    [
        @"*:\Windows*",
        @"*:\System Volume Information*",
        @"*:\$*",
        "*.7z",
        "*.aac",
        "*.avi",
        "*.ba",
        "*.{bik,bk2,bnk,pc_binkvid}",
        "*.br",
        "*.bz2",
        "*.cab",
        "*.dl_",
        "*.docx",
        "*.flac",
        "*.flv",
        "*.gif",
        "*.gz",
        "*.jpeg",
        "*.jpg",
        "*.log",
        "*.lz4",
        "*.lzma",
        "*.lzx",
        "*.m[24]v",
        "*.m4a",
        "*.mkv",
        "*.mp[234]",
        "*.mpeg",
        "*.mpg",
        "*.ogg",
        "*.onepkg",
        "*.png",
        "*.pptx",
        "*.rar",
        "*.upk",
        "*.vob",
        "*.vs[st]x",
        "*.wem",
        "*.webm",
        "*.wm[afv]",
        "*.xap",
        "*.xnb",
        "*.xlsx",
        "*.xz",
        "*.zst",
        "*.zstd",
    ];

    /// <summary>A configuration with every value at its default.</summary>
    public static CompactorConfig Default { get; } = new();

    /// <summary>
    /// Report sizes in decimal units (kB, MB) rather than binary ones (KiB, MiB).
    /// </summary>
    [JsonPropertyName("decimal")]
    public bool Decimal { get; init; }

    /// <summary>The WOF algorithm to compact with.</summary>
    [JsonPropertyName("compression")]
    public CompressionAlgorithm Compression { get; init; } = CompressionAlgorithmExtensions.Default;

    /// <summary>Glob patterns for paths that must never be compacted.</summary>
    [JsonPropertyName("excludes")]
    public IReadOnlyList<string> Excludes { get; init; } = DefaultExcludes;

    /// <summary>Compiles <see cref="Excludes"/>.</summary>
    /// <exception cref="GlobPatternException">A pattern is malformed.</exception>
    public GlobSet BuildExcludes() => GlobSet.Build(Excludes);

    /// <summary>Compiles <see cref="Excludes"/>, reporting the first bad pattern.</summary>
    public bool TryBuildExcludes(out GlobSet? excludes, out string? error) =>
        GlobSet.TryBuild(Excludes, out excludes, out error);
}
