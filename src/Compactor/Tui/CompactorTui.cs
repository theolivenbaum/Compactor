using Terminal.Gui.App;

namespace Compactor.Cli.Tui;

/// <summary>Entry point for the terminal user interface.</summary>
public static class CompactorTui
{
    /// <summary>
    /// Creates a Terminal.Gui application, runs the main window, and tears it down
    /// cleanly even if the window throws.
    /// </summary>
    /// <param name="session">Settings, cache, and platform backend.</param>
    /// <param name="initialPath">A folder to select on startup, if any.</param>
    /// <param name="driverName">
    /// Forces a specific Terminal.Gui driver — <c>windows</c>, <c>dotnet</c>, or
    /// <c>ansi</c>. Leave null to autodetect.
    /// </param>
    public static int Run(CompactorSession session, string? initialPath = null, string? driverName = null)
    {
        // The instance model rather than the static Application: the static one is
        // deprecated in Terminal.Gui v2 and disposing the instance is what releases
        // the terminal, which matters when the tool exits after a long run.
        using var app = Application.Create(timeProvider: null);
        app.Init(driverName);

        using var window = new MainWindow(session, initialPath);
        app.Run(window, errorHandler: null);

        return window.ExitCode;
    }
}
