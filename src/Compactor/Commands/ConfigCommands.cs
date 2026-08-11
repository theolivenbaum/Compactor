using Compactor.Core;
using Compactor.Core.Configuration;

namespace Compactor.Cli.Commands;

/// <summary>The <c>config</c> subcommands, for scripting the settings file.</summary>
public static class ConfigCommands
{
    /// <summary>Prints the effective configuration and where it lives.</summary>
    public static int Show(CompactorSession session)
    {
        var config = session.Config.Current;

        Console.WriteLine($"Config file : {session.Config.Path ?? "(in memory)"}");
        Console.WriteLine($"Cache file  : {AppPaths.IncompressibleDbPath}");
        Console.WriteLine($"Algorithm   : {config.Compression.ToDisplayString()}");
        Console.WriteLine($"Size units  : {(config.Decimal ? "decimal (kB, MB)" : "binary (KiB, MiB)")}");
        Console.WriteLine($"Exclusions  : {config.Excludes.Count:N0} pattern(s)");

        foreach (var pattern in config.Excludes)
        {
            Console.WriteLine($"  {pattern}");
        }

        if (!config.TryBuildExcludes(out _, out var error))
        {
            ConsoleReporter.Error($"Warning: {error}");
            return ExitCodes.UsageError;
        }

        return ExitCodes.Success;
    }

    /// <summary>Restores the shipped defaults.</summary>
    public static int Reset(CompactorSession session)
    {
        session.Config.Replace(CompactorConfig.Default);

        try
        {
            session.Config.Save();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ConsoleReporter.Error($"Could not write {session.Config.Path}: {e.Message}");
            return ExitCodes.UsageError;
        }

        Console.WriteLine($"Reset {session.Config.Path ?? "the configuration"} to defaults.");
        return ExitCodes.Success;
    }

    /// <summary>Sets the default algorithm and/or the size units.</summary>
    public static int Set(
        CompactorSession session,
        CompressionAlgorithm? algorithm,
        bool? useDecimalSizes)
    {
        if (algorithm is null && useDecimalSizes is null)
        {
            ConsoleReporter.Error("Nothing to set. Pass --algorithm and/or --decimal.");
            return ExitCodes.UsageError;
        }

        var updated = session.Config.Current with
        {
            Compression = algorithm ?? session.Config.Current.Compression,
            Decimal = useDecimalSizes ?? session.Config.Current.Decimal,
        };

        session.Config.Replace(updated);

        try
        {
            session.Config.Save();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ConsoleReporter.Error($"Could not write {session.Config.Path}: {e.Message}");
            return ExitCodes.UsageError;
        }

        Console.WriteLine($"Algorithm  : {updated.Compression.ToDisplayString()}");
        Console.WriteLine($"Size units : {(updated.Decimal ? "decimal" : "binary")}");
        return ExitCodes.Success;
    }

    /// <summary>Empties the incompressible-path cache so every file is retried.</summary>
    public static int ForgetIncompressible(CompactorSession session)
    {
        session.Incompressible.Load();
        var count = session.Incompressible.Count;

        session.Incompressible.Clear();

        Console.WriteLine($"Forgot {count:N0} remembered incompressible path(s).");
        return ExitCodes.Success;
    }

    /// <summary>Reports whether this machine can compact anything.</summary>
    public static int Status(CompactorSession session)
    {
        Console.WriteLine($"Compactor {CompactorSession.Version}");
        Console.WriteLine($"Runtime  : {Environment.Version} on "
                        + System.Runtime.InteropServices.RuntimeInformation.OSDescription.Trim());
        Console.WriteLine($"Compaction : {(session.Backend.IsSupported ? "available" : "unavailable")}");

        if (!session.Backend.IsSupported)
        {
            Console.WriteLine($"  {session.Backend.UnsupportedReason}");
        }

        Console.WriteLine($"On-disk sizes : {(Core.Platform.PhysicalSize.IsSupported
            ? "measured"
            : "not available; logical sizes are reported instead")}");

        return ExitCodes.Success;
    }
}
