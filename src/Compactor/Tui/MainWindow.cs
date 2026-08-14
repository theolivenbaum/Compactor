using Compactor.Core;
using Compactor.Core.Jobs;
using Compactor.Core.Scanning;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Compactor.Cli.Tui;

/// <summary>What the window is currently able to do.</summary>
internal enum UiState
{
    /// <summary>No folder chosen yet.</summary>
    NoFolder,

    /// <summary>A folder is selected but has not been scanned.</summary>
    Ready,

    /// <summary>A scan is running.</summary>
    Scanning,

    /// <summary>A scan finished; results are on screen.</summary>
    Scanned,

    /// <summary>Compaction or expansion is running.</summary>
    Working,
}

/// <summary>
/// Compactor's main screen: pick a folder, see what is in it, compact or expand
/// it, and watch the on-disk figure move.
/// </summary>
/// <remarks>
/// This replaces the embedded web view the Rust build shipped — an HTML page
/// driven over a JSON bridge, which is why <c>gui.rs</c> needed request and
/// response enums for messages like <c>Paused</c> and <c>Scanned</c>. Here the
/// views are the state, so the bridge is gone; background work reaches the UI
/// through the view's own <c>IApplication.Invoke</c>.
/// </remarks>
internal sealed class MainWindow : Window
{
    private readonly CompactorSession _session;

    private readonly TextField _folderField;
    private readonly Button _browseButton;
    private readonly TableView _summaryTable;
    private readonly ProgressBar _progressBar;
    private readonly Label _progressLabel;
    private readonly Label _statusLabel;
    private readonly Button _analyseButton;
    private readonly Button _compactButton;
    private readonly Button _expandButton;
    private readonly Button _pauseButton;
    private readonly Button _stopButton;
    private readonly Button _settingsButton;

    private CancellationTokenSource? _cancellation;
    private PauseTokenSource? _pauseSource;
    private FolderInfo? _folder;
    private FolderSummary _summary = FolderSummary.Empty;
    private UiState _state = UiState.NoFolder;

    public MainWindow(CompactorSession session, string? initialPath)
    {
        _session = session;

        Title = $"Compactor {CompactorSession.Version} — ^Q to quit";
        BorderStyle = LineStyle.Rounded;

        var folderLabel = new Label
        {
            X = 1,
            Y = 0,
            Text = "F_older:",
        };

        _folderField = new TextField
        {
            X = Pos.Right(folderLabel) + 1,
            Y = 0,
            Width = Dim.Fill(14),
            Text = initialPath ?? string.Empty,
        };
        _folderField.TextChanged += (_, _) => OnFolderTextChanged();

        _browseButton = new Button
        {
            X = Pos.Right(_folderField) + 1,
            Y = 0,
            Text = "_Browse",
        };
        _browseButton.Accepting += (_, e) =>
        {
            e.Handled = true;
            ChooseFolder();
        };

        var summaryFrame = new FrameView
        {
            X = 1,
            Y = 2,
            Width = Dim.Fill(1),
            Height = Dim.Fill(9),
            Title = "Summary",
            BorderStyle = LineStyle.Single,
            CanFocus = true,
        };

        _summaryTable = new TableView
        {
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill(),
            FullRowSelect = true,
            MultiSelect = false,
            Style = new TableStyle
            {
                ShowHorizontalHeaderOverline = false,
                ShowHorizontalHeaderUnderline = true,
                ShowVerticalCellLines = false,
                ShowVerticalHeaderLines = false,
                ExpandLastColumn = true,
            },
        };
        summaryFrame.Add(_summaryTable);

        _progressBar = new ProgressBar
        {
            X = 1,
            Y = Pos.AnchorEnd(6),
            Width = Dim.Fill(11),
            Fraction = 0f,
        };

        _progressLabel = new Label
        {
            X = Pos.Right(_progressBar) + 1,
            Y = Pos.AnchorEnd(6),
            Width = 8,
            Text = string.Empty,
        };

        // Two rows with wrapping: status text runs long — an unsupported-platform
        // explanation or a deep path both overflow a single line at any width.
        _statusLabel = new Label
        {
            X = 1,
            Y = Pos.AnchorEnd(5),
            Width = Dim.Fill(1),
            Height = 2,
            Text = "Choose a folder to begin.",
        };
        _statusLabel.TextFormatter.WordWrap = true;

        var hintsLabel = new Label
        {
            X = 1,
            Y = Pos.AnchorEnd(3),
            Width = Dim.Fill(1),
            Text = "^O folder   ^R re-analyse   ^P pause/resume   Esc stop   ^Q quit",
        };

        _analyseButton = MakeActionButton("_Analyse", 1, StartScan);
        _compactButton = MakeActionButton("_Compact", Pos.Right(_analyseButton) + 1, StartCompress);
        _expandButton = MakeActionButton("_Expand", Pos.Right(_compactButton) + 1, StartExpand);
        _pauseButton = MakeActionButton("_Pause", Pos.Right(_expandButton) + 1, TogglePause);
        _stopButton = MakeActionButton("_Stop", Pos.Right(_pauseButton) + 1, Stop);
        _settingsButton = MakeActionButton("Se_ttings", Pos.Right(_stopButton) + 1, OpenSettings);

        Add(
            folderLabel,
            _folderField,
            _browseButton,
            summaryFrame,
            _progressBar,
            _progressLabel,
            _statusLabel,
            hintsLabel,
            _analyseButton,
            _compactButton,
            _expandButton,
            _pauseButton,
            _stopButton,
            _settingsButton);

        AddKeyBindings();
        RefreshSummaryTable();
        SetState(string.IsNullOrWhiteSpace(_folderField.Text) ? UiState.NoFolder : UiState.Ready);

        if (!_session.Backend.IsSupported)
        {
            // Say so up front rather than letting the user queue work that cannot run.
            _statusLabel.Text = _session.Backend.UnsupportedReason ?? "Compaction unavailable.";
        }
    }

    /// <summary>
    /// The process exit code once the window closes. Non-zero when the last
    /// compaction run had per-file failures, so a Compactor session driven from a
    /// script reports the same way the headless commands do.
    /// </summary>
    public int ExitCode { get; private set; }

    private Button MakeActionButton(string text, Pos x, Action action)
    {
        var button = new Button
        {
            X = x,
            Y = Pos.AnchorEnd(2),
            Text = text,
        };

        button.Accepting += (_, e) =>
        {
            e.Handled = true;
            action();
        };

        return button;
    }

    private void AddKeyBindings()
    {
        KeyDown += (_, key) =>
        {
            if (key == Key.Q.WithCtrl)
            {
                key.Handled = true;
                Quit();
            }
            else if (key == Key.O.WithCtrl)
            {
                key.Handled = true;
                ChooseFolder();
            }
            else if (key == Key.R.WithCtrl && _analyseButton.Enabled)
            {
                key.Handled = true;
                StartScan();
            }
            else if (key == Key.P.WithCtrl && _pauseButton.Enabled)
            {
                key.Handled = true;
                TogglePause();
            }
            else if (key == Key.Esc && _stopButton.Enabled)
            {
                key.Handled = true;
                Stop();
            }
        };
    }

    private void Quit()
    {
        // Stopping first means the worker sees cancellation and unwinds its
        // file handles instead of being abandoned mid-compaction.
        _cancellation?.Cancel();
        _pauseSource?.Resume();
        RequestStop();
    }

    private void OnFolderTextChanged()
    {
        if (_state is UiState.Scanning or UiState.Working)
        {
            return;
        }

        _folder = null;
        _summary = FolderSummary.Empty;
        RefreshSummaryTable();
        SetState(string.IsNullOrWhiteSpace(_folderField.Text) ? UiState.NoFolder : UiState.Ready);
    }

    private void ChooseFolder()
    {
        using var dialog = new OpenDialog
        {
            Title = "Select a folder",
            OpenMode = OpenMode.Directory,
            AllowsMultipleSelection = false,
            MustExist = true,
        };

        var start = _folderField.Text;
        if (!string.IsNullOrWhiteSpace(start) && Directory.Exists(start))
        {
            dialog.Path = start;
        }

        App!.Run(dialog, errorHandler: null);

        if (dialog.Canceled)
        {
            return;
        }

        var chosen = dialog.MultiSelected.Count > 0 ? dialog.MultiSelected[0] : dialog.Path;

        if (!string.IsNullOrWhiteSpace(chosen))
        {
            _folderField.Text = chosen;
            StartScan();
        }
    }

    private void OpenSettings()
    {
        using var dialog = new SettingsDialog(_session);
        App!.Run(dialog, errorHandler: null);

        if (dialog.Saved)
        {
            _statusLabel.Text = "Settings saved. Re-analyse to apply the new exclusions.";
        }
    }

    private void StartScan()
    {
        var path = _folderField.Text?.Trim();

        if (string.IsNullOrWhiteSpace(path))
        {
            Warn("No folder", "Choose a folder first.");
            return;
        }

        if (!Directory.Exists(path))
        {
            Warn("Not found", $"'{path}' does not exist.");
            return;
        }

        if (!_session.Config.Current.TryBuildExcludes(out var excludes, out var error))
        {
            Warn("Invalid exclusions", error!);
            return;
        }

        var cancellation = ResetControls();
        var pause = _pauseSource!.Token;

        SetState(UiState.Scanning);
        _statusLabel.Text = "Scanning...";
        _progressBar.Fraction = 0f;
        _progressLabel.Text = string.Empty;

        var scanner = new FolderScanner(excludes!, _session.Incompressible);
        var progress = new UiProgress<ScanProgress>(OnScanProgress);
        var started = TimeProvider.System.GetTimestamp();

        _ = RunBackgroundAsync(
            () => scanner.ScanAsync(path, progress, pause, cancellation.Token),
            result =>
            {
                _folder = result.Folder;
                _summary = result.Folder.Summary;
                RefreshSummaryTable();

                var elapsed = SizeFormatter.FormatDuration(
                    TimeProvider.System.GetElapsedTime(started));

                _statusLabel.Text = result.Completed
                    ? $"Scanned {_summary.TotalCount:N0} files in {elapsed}."
                    : $"Scan stopped after {elapsed}; results are partial.";

                if (result.Errors.Count > 0)
                {
                    _statusLabel.Text += $" {result.Errors.Count:N0} path(s) unreadable.";
                }

                _progressBar.Fraction = 1f;
                _progressLabel.Text = string.Empty;
                SetState(UiState.Scanned);
            });
    }

    private void StartCompress()
    {
        if (!TryBeginCompaction(FileKind.Compressible, "compact", out var folder))
        {
            return;
        }

        var algorithm = _session.Config.Current.Compression;
        var cancellation = ResetControls();
        var pause = _pauseSource!.Token;

        SetState(UiState.Working);
        _statusLabel.Text = $"Compacting with {algorithm.ToDisplayString()}...";

        var engine = NewEngine();
        var progress = new UiProgress<CompactionProgress>(OnCompactionProgress);

        _ = RunBackgroundAsync(
            () => engine.CompressAsync(folder!, algorithm, progress, pause, cancellation.Token),
            OnCompactionFinished);
    }

    private void StartExpand()
    {
        if (!TryBeginCompaction(FileKind.Compressed, "expand", out var folder))
        {
            return;
        }

        var cancellation = ResetControls();
        var pause = _pauseSource!.Token;

        SetState(UiState.Working);
        _statusLabel.Text = "Expanding...";

        var engine = NewEngine();
        var progress = new UiProgress<CompactionProgress>(OnCompactionProgress);

        _ = RunBackgroundAsync(
            () => engine.ExpandAsync(folder!, progress, pause, cancellation.Token),
            OnCompactionFinished);
    }

    private CompactionEngine NewEngine() =>
        new(_session.Backend, _session.Incompressible);

    private bool TryBeginCompaction(FileKind kind, string verb, out FolderInfo? folder)
    {
        folder = _folder;

        if (folder is null)
        {
            Warn("Not analysed", "Analyse the folder first.");
            return false;
        }

        if (!_session.Backend.IsSupported)
        {
            Warn(
                "Not supported here",
                _session.Backend.UnsupportedReason
                ?? "Filesystem compaction is not available on this platform.");
            return false;
        }

        if (folder.Count(kind) == 0)
        {
            _statusLabel.Text = $"Nothing to {verb}.";
            return false;
        }

        return true;
    }

    private void OnCompactionFinished(CompactionResult result)
    {
        _summary = _folder?.Summary ?? FolderSummary.Empty;
        RefreshSummaryTable();

        var verb = result.Phase == CompactionPhase.Compressing ? "Compacted" : "Expanded";
        var elapsed = SizeFormatter.FormatDuration(result.Elapsed);
        var decimalSizes = _session.Config.Current.Decimal;
        var reclaimed = result.Saved >= 0
            ? $"reclaimed {SizeFormatter.Format(result.Saved, decimalSizes)}"
            : $"gave back {SizeFormatter.Format(-result.Saved, decimalSizes)}";

        var text = $"{verb} {result.Succeeded:N0} of {result.Processed:N0} files in {elapsed}, {reclaimed}.";

        if (result.Incompressible > 0)
        {
            text += $" {result.Incompressible:N0} incompressible.";
        }

        if (result.Failed > 0)
        {
            text += $" {result.Failed:N0} failed.";
        }

        if (!result.Completed)
        {
            text += " Stopped early.";
        }

        ExitCode = result.Failed > 0 ? Commands.ExitCodes.PartialFailure : Commands.ExitCodes.Success;

        _statusLabel.Text = text;
        _progressBar.Fraction = result.Processed == 0 ? 0f : 1f;
        _progressLabel.Text = string.Empty;
        SetState(UiState.Scanned);

        if (result.Errors.Count > 0)
        {
            ShowErrors(result.Errors);
        }
    }

    private void ShowErrors(IReadOnlyList<string> errors)
    {
        var shown = errors.Take(20);
        var message = string.Join(Environment.NewLine, shown);

        if (errors.Count > 20)
        {
            message += $"{Environment.NewLine}... and {errors.Count - 20:N0} more.";
        }

        MessageBox.ErrorQuery(
            App!,
            $"{errors.Count:N0} file(s) failed",
            message,
            "_OK");
    }

    /// <summary>
    /// Runs <paramref name="work"/> off the UI thread and applies
    /// <paramref name="onSuccess"/> back on it. Failures become a message box
    /// rather than an unobserved task exception.
    /// </summary>
    private async Task RunBackgroundAsync<T>(Func<Task<T>> work, Action<T> onSuccess)
    {
        try
        {
            var result = await work().ConfigureAwait(false);
            App?.Invoke(() => onSuccess(result));
        }
        catch (OperationCanceledException)
        {
            App?.Invoke(() =>
            {
                _statusLabel.Text = "Stopped.";
                SetState(_folder is null ? UiState.Ready : UiState.Scanned);
            });
        }
        catch (Exception e)
        {
            App?.Invoke(() =>
            {
                _statusLabel.Text = $"Failed: {e.Message}";
                SetState(_folder is null ? UiState.Ready : UiState.Scanned);
                MessageBox.ErrorQuery(App!, "Error", e.Message, "_OK");
            });
        }
    }

    private void OnScanProgress(ScanProgress progress)
    {
        App?.Invoke(() =>
        {
            // The scan emits a final report just before returning. If that lands
            // after the completion handler has run, it would overwrite the result
            // line with "Scanning..." again — so ignore anything that arrives once
            // the run is over.
            if (_state != UiState.Scanning)
            {
                return;
            }

            _summary = progress.Summary;
            RefreshSummaryTable();

            _statusLabel.Text = string.IsNullOrEmpty(progress.CurrentPath)
                ? "Scanning..."
                : $"Scanning: {Shorten(progress.CurrentPath)}";

            // A scan has no denominator, so pulse rather than invent a fraction.
            _progressBar.Pulse();
        });
    }

    private void OnCompactionProgress(CompactionProgress progress)
    {
        App?.Invoke(() =>
        {
            if (_state != UiState.Working)
            {
                return;
            }

            _summary = progress.Summary;
            RefreshSummaryTable();

            var verb = progress.Phase == CompactionPhase.Compressing ? "Compacting" : "Expanding";
            var paused = _pauseSource?.IsPaused == true ? " (paused)" : string.Empty;

            _statusLabel.Text = $"{verb}{paused} {progress.Done:N0}/{progress.Total:N0}: "
                              + Shorten(progress.CurrentPath);

            if (progress.Fraction is { } fraction)
            {
                _progressBar.Fraction = (float)fraction;
                _progressLabel.Text = $"{fraction * 100,5:F1}%";
            }
        });
    }

    private void TogglePause()
    {
        if (_pauseSource is null)
        {
            return;
        }

        var paused = _pauseSource.Toggle();
        _pauseButton.Text = paused ? "Resu_me" : "_Pause";

        if (paused)
        {
            _statusLabel.Text = "Paused. The file in flight will finish first.";
        }
    }

    private void Stop()
    {
        // Resume before cancelling: a worker blocked on the pause gate has to wake
        // up before it can notice the cancellation.
        _pauseSource?.Resume();
        _pauseButton.Text = "_Pause";
        _cancellation?.Cancel();
        _statusLabel.Text = "Stopping...";
        _stopButton.Enabled = false;
    }

    private CancellationTokenSource ResetControls()
    {
        _cancellation?.Dispose();
        _pauseSource?.Dispose();

        _cancellation = new CancellationTokenSource();
        _pauseSource = new PauseTokenSource();
        _pauseButton.Text = "_Pause";

        return _cancellation;
    }

    private void SetState(UiState state)
    {
        _state = state;

        var idle = state is UiState.NoFolder or UiState.Ready or UiState.Scanned;
        var busy = !idle;
        var supported = _session.Backend.IsSupported;

        _folderField.ReadOnly = busy;
        _browseButton.Enabled = idle;
        _settingsButton.Enabled = idle;
        _analyseButton.Enabled = idle && state != UiState.NoFolder;
        _compactButton.Enabled = state == UiState.Scanned && supported && _folder?.Count(FileKind.Compressible) > 0;
        _expandButton.Enabled = state == UiState.Scanned && supported && _folder?.Count(FileKind.Compressed) > 0;
        _pauseButton.Enabled = busy;
        _stopButton.Enabled = busy;

        SetNeedsDraw();
    }

    private void RefreshSummaryTable()
    {
        var useDecimal = _session.Config.Current.Decimal;

        var rows = new List<SummaryRow>
        {
            SummaryRow.For("Compressible", _summary.Compressible, useDecimal),
            SummaryRow.For("Compressed", _summary.Compressed, useDecimal),
            SummaryRow.For("Skipped", _summary.Skipped, useDecimal),
            new(
                "Total",
                $"{_summary.TotalCount:N0}",
                SizeFormatter.Format(_summary.LogicalSize, useDecimal),
                SizeFormatter.Format(_summary.PhysicalSize, useDecimal),
                SizeFormatter.FormatRatio(_summary.Ratio),
                SizeFormatter.Format(_summary.Saved, useDecimal)),
        };

        _summaryTable.Table = new EnumerableTableSource<SummaryRow>(
            rows,
            new Dictionary<string, Func<SummaryRow, object>>
            {
                ["Group"] = r => r.Group,
                ["Files"] = r => r.Files,
                ["Logical"] = r => r.Logical,
                ["On disk"] = r => r.Physical,
                ["Ratio"] = r => r.Ratio,
                ["Saved"] = r => r.Saved,
            });

        _summaryTable.SetNeedsDraw();
    }

    private void Warn(string title, string message) =>
        MessageBox.ErrorQuery(App!, title, message, "_OK");

    private static string Shorten(string path) =>
        path.Length <= 60 ? path : "..." + path[^57..];

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _cancellation?.Cancel();
            _cancellation?.Dispose();
            _pauseSource?.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <summary>One row of the summary table, pre-formatted for display.</summary>
    private readonly record struct SummaryRow(
        string Group,
        string Files,
        string Logical,
        string Physical,
        string Ratio,
        string Saved)
    {
        public static SummaryRow For(string group, GroupSummary summary, bool useDecimal) => new(
            group,
            $"{summary.Count:N0}",
            SizeFormatter.Format(summary.LogicalSize, useDecimal),
            SizeFormatter.Format(summary.PhysicalSize, useDecimal),
            SizeFormatter.FormatRatio(summary.Ratio),
            SizeFormatter.Format(Math.Max(0, summary.LogicalSize - summary.PhysicalSize), useDecimal));
    }
}

/// <summary>
/// An <see cref="IProgress{T}"/> that hands the value straight to its handler.
/// </summary>
/// <remarks>
/// <see cref="Progress{T}"/> captures a <see cref="SynchronizationContext"/> at
/// construction and posts through it. Constructed on the UI thread but reported
/// from a thread-pool worker, that indirection reorders reports relative to the
/// task continuation — which showed up as a finished scan still saying
/// "Scanning...". The handler marshals to the UI thread itself, so no context
/// hop is wanted here.
/// </remarks>
internal sealed class UiProgress<T>(Action<T> handler) : IProgress<T>
{
    /// <inheritdoc />
    public void Report(T value) => handler(value);
}
