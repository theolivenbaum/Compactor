using Compactor.Core;
using Compactor.Core.Jobs;
using Compactor.Core.Scanning;

namespace Compactor.Cli.Commands;

/// <summary>
/// Prints scan and compaction progress to the console, redrawing a single status
/// line when stdout is a terminal and falling back to plain lines when it is
/// redirected into a file or a CI log.
/// </summary>
public sealed class ConsoleReporter(bool useDecimalSizes, bool quiet = false)
{
    private readonly bool _interactive = !Console.IsOutputRedirected && !quiet;
    private int _lastLineLength;

    /// <summary>Progress sink for a folder scan.</summary>
    public IProgress<ScanProgress> ScanProgress => new Progress<ScanProgress>(p =>
        Status($"Scanning: {p.Summary.TotalCount:N0} files, "
             + $"{SizeFormatter.Format(p.Summary.PhysicalSize, useDecimalSizes)} on disk"));

    /// <summary>Progress sink for a compaction run.</summary>
    public IProgress<CompactionProgress> CompactionProgress => new Progress<CompactionProgress>(p =>
    {
        var verb = p.Phase == CompactionPhase.Compressing ? "Compacting" : "Expanding";
        var percent = p.Fraction is { } f ? $"{f * 100,5:F1}%" : "  ...";

        Status($"{verb} {percent}  {p.Done:N0}/{p.Total:N0}  {Truncate(p.CurrentPath, 48)}");
    });

    /// <summary>Overwrites the status line, or prints nothing when quiet.</summary>
    public void Status(string message)
    {
        if (quiet)
        {
            return;
        }

        if (!_interactive)
        {
            return;
        }

        // Pad to erase whatever the previous, possibly longer, line left behind.
        var padded = message.Length < _lastLineLength
            ? message.PadRight(_lastLineLength)
            : message;

        _lastLineLength = message.Length;
        Console.Write('\r');
        Console.Write(padded);
    }

    /// <summary>Ends the status line so ordinary output starts clean.</summary>
    public void ClearStatus()
    {
        if (_interactive && _lastLineLength > 0)
        {
            Console.Write('\r');
            Console.Write(new string(' ', _lastLineLength));
            Console.Write('\r');
            _lastLineLength = 0;
        }
    }

    /// <summary>Writes a line, clearing any in-progress status first.</summary>
    public void Line(string message = "")
    {
        ClearStatus();

        if (!quiet)
        {
            Console.WriteLine(message);
        }
    }

    /// <summary>Writes to stderr; never suppressed by <c>--quiet</c>.</summary>
    public static void Error(string message)
    {
        Console.Error.WriteLine(message);
    }

    /// <summary>Renders a folder summary as an aligned table.</summary>
    public void PrintSummary(string root, FolderSummary summary)
    {
        Line();
        Line(root);
        Line(new string('-', Math.Min(root.Length, 72)));

        PrintRow("Compressible", summary.Compressible);
        PrintRow("Compressed", summary.Compressed);
        PrintRow("Skipped", summary.Skipped);
        Line();
        Line($"{"Total",-14}{summary.TotalCount,10:N0}  "
           + $"{SizeFormatter.Format(summary.LogicalSize, useDecimalSizes),12}  "
           + $"{SizeFormatter.Format(summary.PhysicalSize, useDecimalSizes),12}  "
           + $"{SizeFormatter.FormatRatio(summary.Ratio),7}");

        if (summary.Saved > 0)
        {
            Line($"Saved so far: {SizeFormatter.Format(summary.Saved, useDecimalSizes)}");
        }
    }

    private void PrintRow(string label, GroupSummary group) =>
        Line($"{label,-14}{group.Count,10:N0}  "
           + $"{SizeFormatter.Format(group.LogicalSize, useDecimalSizes),12}  "
           + $"{SizeFormatter.Format(group.PhysicalSize, useDecimalSizes),12}  "
           + $"{SizeFormatter.FormatRatio(group.Ratio),7}");

    /// <summary>Shortens a path from the left, keeping the interesting end.</summary>
    internal static string Truncate(string value, int max) =>
        value.Length <= max ? value : "..." + value[^(max - 3)..];
}
