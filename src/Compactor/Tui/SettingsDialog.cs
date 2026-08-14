using Compactor.Core;
using Compactor.Core.Configuration;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Compactor.Cli.Tui;

/// <summary>
/// Edits the algorithm, the size units, and the exclusion list, refusing to save
/// a pattern list that will not compile.
/// </summary>
internal sealed class SettingsDialog : Dialog
{
    private readonly CompactorSession _session;
    private readonly OptionSelector _algorithmSelector;
    private readonly CheckBox _decimalCheckBox;
    // TextView is marked obsolete in favour of the separate tui-cs/Editor package.
    // A whole editor dependency is not worth it for one multi-line pattern list, and
    // TextView still ships and works.
#pragma warning disable CS0618
    private readonly TextView _excludesView;
#pragma warning restore CS0618
    private readonly Button _saveButton;

    /// <summary>
    /// The chosen algorithm's index into <see cref="CompressionAlgorithmExtensions.All"/>.
    /// Held here rather than read back from the selector on save: OptionSelector
    /// raises ValueChanged(0) while it builds its check boxes, and its Value can
    /// read back as null, so trusting the widget on save turned an untouched dialog
    /// into a silent reset to the first algorithm.
    /// </summary>
    private int _selectedAlgorithmIndex;

    /// <summary>
    /// False until the configured algorithm has been pushed into the selector.
    /// Until then, ValueChanged is layout noise rather than user intent.
    /// </summary>
    private bool _selectorSeeded;

    public SettingsDialog(CompactorSession session)
    {
        _session = session;
        var config = session.Config.Current;

        Title = "Settings";
        Width = Dim.Percent(80);
        Height = Dim.Percent(80);
        BorderStyle = LineStyle.Rounded;

        var algorithmLabel = new Label
        {
            X = 1,
            Y = 0,
            Text = "Compression algorithm:",
        };

        _algorithmSelector = new OptionSelector
        {
            X = 2,
            Y = Pos.Bottom(algorithmLabel),
            Orientation = Orientation.Vertical,

            // Values and Labels are assigned together; SelectorBase pairs them up.
            Values = Enumerable.Range(0, CompressionAlgorithmExtensions.All.Length).ToArray(),
            Labels = CompressionAlgorithmExtensions.All.Select(AlgorithmLabel).ToArray(),
        };

        var selected = Array.IndexOf(CompressionAlgorithmExtensions.All, config.Compression);
        _selectedAlgorithmIndex = selected >= 0
            ? selected
            : Array.IndexOf(CompressionAlgorithmExtensions.All, CompressionAlgorithmExtensions.Default);

        _algorithmSelector.ValueChanged += (_, e) =>
        {
            if (_selectorSeeded
                && e.NewValue is { } index
                && index >= 0
                && index < CompressionAlgorithmExtensions.All.Length)
            {
                _selectedAlgorithmIndex = index;
            }
        };

        // Arrow-key navigation has to start from the option that is actually
        // selected. A FocusedItem assigned at seed time does not survive the
        // selector's own layout, so it is re-applied whenever the selector gains
        // focus — the only moment it matters.
        _algorithmSelector.HasFocusChanged += (_, _) =>
        {
            if (_selectorSeeded && _algorithmSelector.HasFocus)
            {
                _algorithmSelector.FocusedItem = _selectedAlgorithmIndex;
            }
        };

        _decimalCheckBox = new CheckBox
        {
            X = 1,
            Y = Pos.Bottom(_algorithmSelector) + 1,
            Text = "Report sizes in _decimal units (kB, MB) instead of binary (KiB, MiB)",
            Value = config.Decimal ? CheckState.Checked : CheckState.UnChecked,
        };

        var excludesLabel = new Label
        {
            X = 1,
            Y = Pos.Bottom(_decimalCheckBox) + 1,
            Text = "Exclusions — one glob per line. * ? [abc] {a,b} are supported.",
        };

#pragma warning disable CS0618 // See the field declaration.
        _excludesView = new TextView
        {
            X = 1,
            Y = Pos.Bottom(excludesLabel),
            Width = Dim.Fill(1),
            Height = Dim.Fill(2),
            Text = string.Join(Environment.NewLine, config.Excludes),
            WordWrap = false,
            TabKeyAddsTab = false,
        };
#pragma warning restore CS0618

        _saveButton = new Button { Text = "_Save", IsDefault = true };
        _saveButton.Accepting += (_, e) =>
        {
            e.Handled = true;
            Save();
        };

        var resetButton = new Button { Text = "Reset to _defaults" };
        resetButton.Accepting += (_, e) =>
        {
            e.Handled = true;
            ResetToDefaults();
        };

        var cancelButton = new Button { Text = "_Cancel" };
        cancelButton.Accepting += (_, e) =>
        {
            e.Handled = true;
            RequestStop();
        };

        Add(algorithmLabel, _algorithmSelector, _decimalCheckBox, excludesLabel, _excludesView);

        // Save goes last: Dialog lays buttons out in the order they are added, and
        // the primary action belongs on the right.
        AddButton(cancelButton);
        AddButton(resetButton);
        AddButton(_saveButton);

        // Seeded once the selector's check boxes exist: it creates them during
        // layout and drops any value assigned before that, so neither the object
        // initializer nor Initialized is late enough.
        _algorithmSelector.SubViewsLaidOut += (_, _) =>
        {
            if (_selectorSeeded)
            {
                return;
            }

            _algorithmSelector.Value = _selectedAlgorithmIndex;
            _algorithmSelector.FocusedItem = _selectedAlgorithmIndex;

            // Focus starts on Save, not on the selector. Enter is the likeliest
            // first keystroke in a dialog, and on a focused OptionSelector it means
            // "take the focused option" on its way to the default button — which is
            // how an untouched dialog used to overwrite the configured algorithm.
            _saveButton.SetFocus();

            _selectorSeeded = true;
        };
    }

    /// <summary>True when the user saved rather than cancelled.</summary>
    public bool Saved { get; private set; }

    private static string AlgorithmLabel(CompressionAlgorithm algorithm) => algorithm switch
    {
        CompressionAlgorithm.Xpress4k => "XPRESS4K  — fastest, least saving",
        CompressionAlgorithm.Xpress8k => "XPRESS8K  — the balanced default",
        CompressionAlgorithm.Xpress16k => "XPRESS16K — slower, saves more",
        CompressionAlgorithm.Lzx => "LZX       — slowest, saves most",
        _ => algorithm.ToDisplayString(),
    };

    private void ResetToDefaults()
    {
        var defaults = CompactorConfig.Default;

        _selectedAlgorithmIndex = Array.IndexOf(CompressionAlgorithmExtensions.All, defaults.Compression);
        _algorithmSelector.Value = _selectedAlgorithmIndex;
        _algorithmSelector.FocusedItem = _selectedAlgorithmIndex;
        _decimalCheckBox.Value = defaults.Decimal ? CheckState.Checked : CheckState.UnChecked;
        _excludesView.Text = string.Join(Environment.NewLine, defaults.Excludes);
        SetNeedsDraw();
    }

    private void Save()
    {
        var excludes = (_excludesView.Text ?? string.Empty)
            .Split(['\r', '\n'], StringSplitOptions.TrimEntries)
            .Where(line => line.Length > 0)
            .ToArray();

        var algorithm = CompressionAlgorithmExtensions.All[_selectedAlgorithmIndex];

        var updated = _session.Config.Current with
        {
            Compression = algorithm,
            Decimal = _decimalCheckBox.Value == CheckState.Checked,
            Excludes = excludes,
        };

        // Validate before persisting: a bad pattern would otherwise be written to
        // disk and then break every subsequent scan.
        if (!updated.TryBuildExcludes(out _, out var error))
        {
            MessageBox.ErrorQuery(App!, "Invalid exclusion", error!, "_OK");
            return;
        }

        _session.Config.Replace(updated);

        try
        {
            _session.Config.Save();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MessageBox.ErrorQuery(
                App!,
                "Could not save",
                $"{_session.Config.Path}: {e.Message}",
                "_OK");
            return;
        }

        Saved = true;
        RequestStop();
    }
}
