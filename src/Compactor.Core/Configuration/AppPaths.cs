namespace Compactor.Core.Configuration;

/// <summary>
/// Resolves where Compactor keeps its settings and its incompressible-path cache.
/// </summary>
/// <remarks>
/// On Windows these land under <c>%APPDATA%</c> and <c>%LOCALAPPDATA%</c>, close
/// to where the Rust build put them (<c>%LOCALAPPDATA%\Freaky\Compactor</c>).
/// Elsewhere they follow the XDG base directory spec, which is what
/// <see cref="Environment.SpecialFolder.ApplicationData"/> maps to on Unix.
/// </remarks>
public static class AppPaths
{
    private const string AppName = "Compactor";

    /// <summary>Directory holding <c>config.json</c>.</summary>
    public static string ConfigDirectory { get; } = ResolveConfigDirectory();

    /// <summary>Directory holding the incompressible-path cache.</summary>
    public static string CacheDirectory { get; } = ResolveCacheDirectory();

    /// <summary>The settings file.</summary>
    public static string ConfigFilePath { get; } = Path.Combine(ConfigDirectory, "config.json");

    /// <summary>
    /// The append-only database of paths Windows declined to compact.
    /// </summary>
    /// <remarks>
    /// Deliberately not the Rust build's <c>incompressible.dat</c>: the .NET port
    /// hashes with XxHash128 rather than SipHash-2-4, so the two files are not
    /// interchangeable and sharing a name would produce bogus skips.
    /// </remarks>
    public static string IncompressibleDbPath { get; } =
        Path.Combine(CacheDirectory, "incompressible.xxh128.dat");

    private static string ResolveConfigDirectory()
    {
        var root = Environment.GetFolderPath(
            Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);

        return string.IsNullOrEmpty(root)
            ? Path.Combine(FallbackHome(), ".config", AppName)
            : Path.Combine(root, AppName);
    }

    private static string ResolveCacheDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            var local = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolderOption.DoNotVerify);

            if (!string.IsNullOrEmpty(local))
            {
                return Path.Combine(local, AppName, "cache");
            }
        }

        var xdg = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        return !string.IsNullOrEmpty(xdg)
            ? Path.Combine(xdg, AppName)
            : Path.Combine(FallbackHome(), ".cache", AppName);
    }

    private static string FallbackHome()
    {
        var home = Environment.GetFolderPath(
            Environment.SpecialFolder.UserProfile,
            Environment.SpecialFolderOption.DoNotVerify);

        return string.IsNullOrEmpty(home) ? Directory.GetCurrentDirectory() : home;
    }
}
