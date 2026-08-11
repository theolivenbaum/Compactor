using System.CommandLine;
using Compactor.Cli;
using Compactor.Cli.Commands;
using Compactor.Cli.Tui;
using Compactor.Core;

// Compactor runs as a TUI by default and as a plain CLI when given a subcommand,
// so `compactor` opens the interface and `compactor compress D:\Games` does not.

var pathArgument = new Argument<string>("path")
{
    Description = "The folder to work on.",
};

var decimalOption = new Option<bool>("--decimal")
{
    Description = "Report sizes in decimal units (kB, MB) instead of binary (KiB, MiB).",
};

var verboseOption = new Option<bool>("--verbose", "-v")
{
    Description = "List individual files and every error.",
};

var quietOption = new Option<bool>("--quiet", "-q")
{
    Description = "Suppress progress and summaries. Errors still go to stderr.",
};

var algorithmOption = new Option<string?>("--algorithm", "-a")
{
    Description = "Compression algorithm: XPRESS4K, XPRESS8K, XPRESS16K, or LZX.",
}.AcceptOnlyFromAmong("XPRESS4K", "XPRESS8K", "XPRESS16K", "LZX",
                      "xpress4k", "xpress8k", "xpress16k", "lzx");

var dryRunOption = new Option<bool>("--dry-run", "-n")
{
    Description = "Scan and report what would happen, but change nothing.",
};

var noEstimateOption = new Option<bool>("--no-estimate")
{
    Description =
        "Skip the compressibility estimate and hand every file to the platform. "
        + "Slower, but occasionally finds savings the estimator misses.",
};

var parallelismOption = new Option<int>("--parallel", "-j")
{
    Description =
        "How many files to work on at once. 1 (the default) suits spinning disks; "
        + "raise it for an SSD.",
    DefaultValueFactory = _ => 1,
};
parallelismOption.Validators.Add(result =>
{
    var value = result.GetValueOrDefault<int>();
    if (value is < 1 or > 64)
    {
        result.AddError("--parallel must be between 1 and 64.");
    }
});

var tuiPathOption = new Option<string?>("--path", "-p")
{
    Description = "Open the interface with this folder already selected.",
};

// --- analyse -----------------------------------------------------------------

var analyseCommand = new Command("analyse", "Scan a folder and report what would compress. Changes nothing.")
{
    pathArgument,
    decimalOption,
    verboseOption,
    quietOption,
};
analyseCommand.Aliases.Add("analyze");
analyseCommand.SetAction((parse, token) => FolderCommands.AnalyseAsync(
    CompactorSession.Open(),
    parse.GetRequiredValue(pathArgument),
    ReadCommonOptions(parse),
    token));

// --- compress ----------------------------------------------------------------

var compressCommand = new Command("compress", "Compact every eligible file in a folder.")
{
    pathArgument,
    algorithmOption,
    dryRunOption,
    noEstimateOption,
    parallelismOption,
    decimalOption,
    verboseOption,
    quietOption,
};
compressCommand.Aliases.Add("compact");
compressCommand.SetAction((parse, token) => FolderCommands.CompressAsync(
    CompactorSession.Open(),
    parse.GetRequiredValue(pathArgument),
    ReadCompressOptions(parse),
    token));

// --- expand ------------------------------------------------------------------

var expandCommand = new Command("expand", "Remove compaction from every compressed file in a folder.")
{
    pathArgument,
    dryRunOption,
    parallelismOption,
    decimalOption,
    verboseOption,
    quietOption,
};
expandCommand.Aliases.Add("uncompress");
expandCommand.SetAction((parse, token) => FolderCommands.ExpandAsync(
    CompactorSession.Open(),
    parse.GetRequiredValue(pathArgument),
    ReadCompressOptions(parse),
    token));

// --- config ------------------------------------------------------------------

var configShowCommand = new Command("show", "Print the effective configuration and where it lives.");
configShowCommand.SetAction(_ => ConfigCommands.Show(CompactorSession.Open()));

var configResetCommand = new Command("reset", "Restore the shipped defaults.");
configResetCommand.SetAction(_ => ConfigCommands.Reset(CompactorSession.Open()));

var setDecimalOption = new Option<bool?>("--decimal")
{
    Description = "true for decimal size units, false for binary.",
};

var configSetCommand = new Command("set", "Change the default algorithm or size units.")
{
    algorithmOption,
    setDecimalOption,
};
configSetCommand.SetAction(parse => ConfigCommands.Set(
    CompactorSession.Open(),
    ParseAlgorithm(parse.GetValue(algorithmOption)),
    parse.GetValue(setDecimalOption)));

var configForgetCommand = new Command(
    "forget-incompressible",
    "Empty the cache of files previously found incompressible, so they are retried.");
configForgetCommand.SetAction(_ => ConfigCommands.ForgetIncompressible(CompactorSession.Open()));

var configCommand = new Command("config", "Inspect and change Compactor's settings.")
{
    configShowCommand,
    configSetCommand,
    configResetCommand,
    configForgetCommand,
};

// --- status ------------------------------------------------------------------

var statusCommand = new Command("status", "Report whether this machine can compact files.");
statusCommand.SetAction(_ => ConfigCommands.Status(CompactorSession.Open()));

// --- root --------------------------------------------------------------------

var rootCommand = new RootCommand("Compactor — a terminal interface to Windows filesystem compression.")
{
    analyseCommand,
    compressCommand,
    expandCommand,
    configCommand,
    statusCommand,
    tuiPathOption,
};

rootCommand.SetAction(parse => CompactorTui.Run(
    CompactorSession.Open(),
    parse.GetValue(tuiPathOption)));

return rootCommand.Parse(args).Invoke();

static CommonOptions ReadCommonOptions(ParseResult parse) => new(
    UseDecimalSizes: Flag(parse, "--decimal"),
    Verbose: Flag(parse, "--verbose"),
    Quiet: Flag(parse, "--quiet"));

static CompressOptions ReadCompressOptions(ParseResult parse) => new(
    UseDecimalSizes: Flag(parse, "--decimal"),
    Verbose: Flag(parse, "--verbose"),
    Quiet: Flag(parse, "--quiet"),
    Algorithm: ParseAlgorithm(Text(parse, "--algorithm")),
    DryRun: Flag(parse, "--dry-run"),
    NoEstimate: Flag(parse, "--no-estimate"),
    Parallelism: Number(parse, "--parallel", fallback: 1));

static CompressionAlgorithm? ParseAlgorithm(string? value) =>
    string.IsNullOrWhiteSpace(value)
        ? null
        : CompressionAlgorithmExtensions.TryParse(value, out var algorithm)
            ? algorithm
            : null;

// Options are shared between commands but not every command declares all of them
// — `expand` has no --algorithm or --no-estimate. Looking one up by name where it
// was never registered must read as "absent", not throw, so every read goes
// through GetResult first.
static bool Flag(ParseResult parse, string name) =>
    parse.GetResult(name) is not null && parse.GetValue<bool>(name);

static string? Text(ParseResult parse, string name) =>
    parse.GetResult(name) is null ? null : parse.GetValue<string?>(name);

static int Number(ParseResult parse, string name, int fallback) =>
    parse.GetResult(name) is null ? fallback : parse.GetValue<int>(name);
