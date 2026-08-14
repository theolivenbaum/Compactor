using System.Text.Json;
using Compactor.Core;
using Compactor.Core.Configuration;

namespace Compactor.Tests;

/// <summary>
/// Settings have to survive a round trip and, importantly, still read the JSON the
/// Rust build wrote — people upgrading have a <c>config.json</c> already.
/// </summary>
public sealed class ConfigurationTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("compactor-config").FullName;

    private string ConfigPath => Path.Combine(_directory, "config.json");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void SaveThenLoad_RoundTrips()
    {
        var config = new CompactorConfig
        {
            Decimal = true,
            Compression = CompressionAlgorithm.Lzx,
            Excludes = ["*.foo", "*.bar"],
        };

        var file = ConfigFile.Load(ConfigPath);
        file.Replace(config);
        file.Save();

        var reloaded = ConfigFile.Load(ConfigPath).Current;

        Assert.True(reloaded.Decimal);
        Assert.Equal(CompressionAlgorithm.Lzx, reloaded.Compression);
        Assert.Equal(["*.foo", "*.bar"], reloaded.Excludes);
    }

    [Fact]
    public void ReadsTheJsonTheRustBuildWrote()
    {
        // serde serialised the Rust enum by variant name, which the C# member names
        // deliberately match.
        File.WriteAllText(ConfigPath, """
            {
              "decimal": true,
              "compression": "Xpress16k",
              "excludes": [
                "*.rar",
                "*:\\Windows*"
              ]
            }
            """);

        var config = ConfigFile.Load(ConfigPath).Current;

        Assert.True(config.Decimal);
        Assert.Equal(CompressionAlgorithm.Xpress16k, config.Compression);
        Assert.Equal(2, config.Excludes.Count);
        Assert.True(config.BuildExcludes().IsMatch(@"C:\Windows\notepad.exe"));
    }

    [Fact]
    public void MissingFile_YieldsDefaults()
    {
        var config = ConfigFile.Load(Path.Combine(_directory, "nope.json")).Current;

        Assert.Equal(CompactorConfig.Default, config with { Excludes = CompactorConfig.DefaultExcludes });
        Assert.Equal(CompressionAlgorithmExtensions.Default, config.Compression);
    }

    [Fact]
    public void CorruptFile_YieldsDefaultsRatherThanCrashing()
    {
        // Losing a settings file must never stop the tool from starting.
        File.WriteAllText(ConfigPath, "{ this is not json");

        var config = ConfigFile.Load(ConfigPath).Current;

        Assert.Equal(CompressionAlgorithmExtensions.Default, config.Compression);
        Assert.NotEmpty(config.Excludes);
    }

    [Fact]
    public void SaveCreatesMissingDirectories()
    {
        var nested = Path.Combine(_directory, "a", "b", "config.json");
        var file = ConfigFile.Load(nested);

        file.Save();

        Assert.True(File.Exists(nested));
    }

    [Fact]
    public void SaveIsAtomicAndLeavesNoTemporaryBehind()
    {
        var file = ConfigFile.Load(ConfigPath);
        file.Save();
        file.Save();

        Assert.True(File.Exists(ConfigPath));
        Assert.False(File.Exists(ConfigPath + ".tmp"));
    }

    [Fact]
    public void InMemoryConfig_NeverWritesAnything()
    {
        var file = ConfigFile.InMemory();

        file.Replace(file.Current with { Decimal = true });
        file.Save();

        Assert.Null(file.Path);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public void UnknownAlgorithmName_FallsBackToTheDefault()
    {
        File.WriteAllText(ConfigPath, """{ "compression": "Brotli9000" }""");

        // An unparseable enum is a JsonException, which Load treats as "corrupt".
        var config = ConfigFile.Load(ConfigPath).Current;

        Assert.Equal(CompressionAlgorithmExtensions.Default, config.Compression);
    }

    [Theory]
    [InlineData("XPRESS4K", CompressionAlgorithm.Xpress4k)]
    [InlineData("xpress8k", CompressionAlgorithm.Xpress8k)]
    [InlineData(" XPRESS16K ", CompressionAlgorithm.Xpress16k)]
    [InlineData("lzx", CompressionAlgorithm.Lzx)]
    public void AlgorithmNames_Parse(string input, CompressionAlgorithm expected)
    {
        Assert.True(CompressionAlgorithmExtensions.TryParse(input, out var parsed));
        Assert.Equal(expected, parsed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("zstd")]
    public void UnknownAlgorithmNames_AreRejected(string? input)
    {
        Assert.False(CompressionAlgorithmExtensions.TryParse(input, out var parsed));
        Assert.Equal(CompressionAlgorithmExtensions.Default, parsed);
    }

    [Fact]
    public void AlgorithmValues_MatchTheWindowsConstants()
    {
        // These go straight into FILE_PROVIDER_EXTERNAL_INFO_V1.Algorithm, so a
        // renumbering would silently compress with the wrong algorithm.
        Assert.Equal(0, (int)CompressionAlgorithm.Xpress4k);
        Assert.Equal(1, (int)CompressionAlgorithm.Lzx);
        Assert.Equal(2, (int)CompressionAlgorithm.Xpress8k);
        Assert.Equal(3, (int)CompressionAlgorithm.Xpress16k);
    }

    [Fact]
    public void EveryAlgorithm_RoundTripsThroughItsDisplayName()
    {
        foreach (var algorithm in CompressionAlgorithmExtensions.All)
        {
            Assert.True(CompressionAlgorithmExtensions.TryParse(
                algorithm.ToDisplayString(),
                out var parsed));
            Assert.Equal(algorithm, parsed);
        }
    }

    [Fact]
    public void SerialisedJson_UsesTheNamesTheRustBuildUsed()
    {
        var file = ConfigFile.Load(ConfigPath);
        file.Replace(file.Current with { Compression = CompressionAlgorithm.Xpress16k });
        file.Save();

        using var document = JsonDocument.Parse(File.ReadAllText(ConfigPath));

        Assert.Equal("Xpress16k", document.RootElement.GetProperty("compression").GetString());
        Assert.False(document.RootElement.GetProperty("decimal").GetBoolean());
    }
}
