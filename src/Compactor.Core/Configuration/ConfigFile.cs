using System.Text.Json;
using System.Text.Json.Serialization;

namespace Compactor.Core.Configuration;

/// <summary>
/// Reads and writes <see cref="CompactorConfig"/> as JSON, degrading to defaults
/// rather than failing when the file is absent or corrupt.
/// </summary>
public sealed class ConfigFile
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: true) },
    };

    private ConfigFile(string? path, CompactorConfig config)
    {
        Path = path;
        Current = config;
    }

    /// <summary>Where the configuration is persisted, or <c>null</c> for in-memory only.</summary>
    public string? Path { get; }

    /// <summary>The configuration as it currently stands.</summary>
    public CompactorConfig Current { get; private set; }

    /// <summary>An unbacked instance holding the defaults; <see cref="Save"/> is a no-op.</summary>
    public static ConfigFile InMemory() => new(null, CompactorConfig.Default);

    /// <summary>
    /// Loads <paramref name="path"/>. A missing, unreadable, or malformed file
    /// yields the defaults, matching the original Compactor's behaviour — losing
    /// a settings file should never stop the tool from starting.
    /// </summary>
    public static ConfigFile Load(string path)
    {
        try
        {
            var json = File.ReadAllText(path);
            var config = JsonSerializer.Deserialize<CompactorConfig>(json, SerializerOptions);
            return new ConfigFile(path, config ?? CompactorConfig.Default);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new ConfigFile(path, CompactorConfig.Default);
        }
    }

    /// <summary>Replaces the in-memory configuration without writing to disk.</summary>
    public void Replace(CompactorConfig config) => Current = config;

    /// <summary>Writes the current configuration to <see cref="Path"/>, creating its directory.</summary>
    public void Save()
    {
        if (Path is null)
        {
            return;
        }

        var directory = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // Write via a temporary file so an interrupted save cannot truncate the
        // existing settings.
        var temporary = Path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(Current, SerializerOptions));
        File.Move(temporary, Path, overwrite: true);
    }
}
