using System.Reflection;
using Compactor.Core.Configuration;
using Compactor.Core.Persistence;
using Compactor.Core.Platform;

namespace Compactor.Cli;

/// <summary>
/// The process-wide services every command needs: settings, the incompressible
/// cache, and the platform backend.
/// </summary>
/// <remarks>
/// The Rust build kept these in <c>lazy_static!</c> globals guarded by
/// <c>RwLock</c>. Passing one of these around instead keeps the CLI commands and
/// the TUI testable without a global to reset between cases.
/// </remarks>
public sealed class CompactorSession
{
    private CompactorSession(ConfigFile config, HashFilter incompressible, ICompactionBackend backend)
    {
        Config = config;
        Incompressible = incompressible;
        Backend = backend;
    }

    /// <summary>The user's settings, and the file they came from.</summary>
    public ConfigFile Config { get; }

    /// <summary>The cache of paths Windows declined to compress.</summary>
    public HashFilter Incompressible { get; }

    /// <summary>The platform's compaction backend.</summary>
    public ICompactionBackend Backend { get; }

    /// <summary>Version string for the about box and <c>--version</c>.</summary>
    public static string Version { get; } = ResolveVersion();

    /// <summary>Opens the session backed by the user's real config and cache files.</summary>
    public static CompactorSession Open() => new(
        ConfigFile.Load(AppPaths.ConfigFilePath),
        new HashFilter(AppPaths.IncompressibleDbPath),
        CompactionBackend.Current);

    /// <summary>Opens a session that touches no files. For tests and dry runs.</summary>
    public static CompactorSession InMemory(ICompactionBackend? backend = null) => new(
        ConfigFile.InMemory(),
        new HashFilter(),
        backend ?? CompactionBackend.Current);

    private static string ResolveVersion()
    {
        var assembly = typeof(CompactorSession).Assembly;

        // InformationalVersion carries the +sourcerevision suffix from
        // SourceLink; trim it, the commit is not interesting in a title bar.
        var informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        if (!string.IsNullOrEmpty(informational))
        {
            var plus = informational.IndexOf('+');
            return plus > 0 ? informational[..plus] : informational;
        }

        return assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    }
}
