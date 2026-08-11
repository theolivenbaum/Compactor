using Compactor.Core;

namespace Compactor.Cli.Commands;

/// <summary>Options every command accepts.</summary>
/// <param name="UseDecimalSizes">Report sizes in kB/MB rather than KiB/MiB.</param>
/// <param name="Verbose">List individual files and every error.</param>
/// <param name="Quiet">Suppress progress and summaries; errors still go to stderr.</param>
public readonly record struct CommonOptions(
    bool UseDecimalSizes = false,
    bool Verbose = false,
    bool Quiet = false);

/// <summary>Options for <c>compress</c> and <c>expand</c>.</summary>
/// <param name="UseDecimalSizes">Report sizes in kB/MB rather than KiB/MiB.</param>
/// <param name="Verbose">List individual files and every error.</param>
/// <param name="Quiet">Suppress progress and summaries.</param>
/// <param name="Algorithm">Override the configured algorithm.</param>
/// <param name="DryRun">Scan and report, but change nothing.</param>
/// <param name="NoEstimate">
/// Skip the compressibility estimate and hand every file to the platform.
/// </param>
/// <param name="Parallelism">How many files to work on at once.</param>
public readonly record struct CompressOptions(
    bool UseDecimalSizes = false,
    bool Verbose = false,
    bool Quiet = false,
    CompressionAlgorithm? Algorithm = null,
    bool DryRun = false,
    bool NoEstimate = false,
    int Parallelism = 1)
{
    /// <summary>Widens to the options shared with <c>analyse</c>.</summary>
    public static implicit operator CommonOptions(CompressOptions options) =>
        new(options.UseDecimalSizes, options.Verbose, options.Quiet);
}
