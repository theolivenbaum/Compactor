# CLAUDE.md — Compactor development

Compactor is a .NET 10 terminal tool for Windows filesystem compression, ported
from the Rust original that lives in [`.reference/rust/`](.reference/rust/).

Read this before changing anything. The `.reference/rust/` tree is **read-only
history** — consult it to understand intent, never edit it, and never make the
build depend on it.

## Repository layout

```
Compactor/
├── src/
│   ├── Compactor.Core/          # the library — no UI, no console, no Terminal.Gui
│   │   ├── CompressionAlgorithm.cs      # the WOF algorithm enum + parsing
│   │   ├── SizeFormatter.cs             # human-readable sizes, ratios, durations
│   │   ├── Configuration/
│   │   │   ├── AppPaths.cs              # where config and cache live
│   │   │   ├── CompactorConfig.cs       # the settings record + default excludes
│   │   │   ├── ConfigFile.cs            # JSON load/save
│   │   │   └── GlobSet.cs               # glob → regex, the globset dialect
│   │   ├── Estimation/Compresstimator.cs   # LZ4 sampling
│   │   ├── Interop/WofInterop.cs        # LibraryImport declarations
│   │   ├── Jobs/
│   │   │   ├── CompactionEngine.cs      # drives a whole folder
│   │   │   ├── FileCompactor.cs         # one file: lock, estimate, ioctl, restore
│   │   │   └── PauseToken.cs            # pause as a first-class token
│   │   ├── Persistence/HashFilter.cs    # append-only incompressible-path cache
│   │   ├── Platform/
│   │   │   ├── CompactionBackend.cs     # platform selection
│   │   │   ├── ICompactionBackend.cs    # the seam
│   │   │   ├── PhysicalSize.cs          # on-disk size per platform
│   │   │   ├── UnsupportedCompactionBackend.cs
│   │   │   └── WindowsWofBackend.cs
│   │   └── Scanning/
│   │       ├── FolderInfo.cs            # the three buckets + summaries
│   │       └── FolderScanner.cs         # the walk
│   ├── Compactor/               # the dotnet tool
│   │   ├── Program.cs                   # System.CommandLine wiring
│   │   ├── CompactorSession.cs          # config + cache + backend, passed around
│   │   ├── Commands/                    # headless analyse/compress/expand/config
│   │   └── Tui/                         # Terminal.Gui screens
│   └── Compactor.Tests/         # xUnit v3
├── .reference/rust/             # the original Rust implementation (do not edit)
├── .devops/build-nuget.yml      # Azure Pipelines: pack + push to NuGet
├── .github/workflows/ci.yml     # GitHub Actions: build + test on Linux and Windows
├── Directory.Build.props        # shared TFM, nullable, package metadata
└── Compactor.slnx
```

## Architectural rules

**`Compactor.Core` never references a UI.** No `Console`, no Terminal.Gui, no
`System.CommandLine`. It reports progress through `IProgress<T>` and takes
`CancellationToken` and `PauseToken`. This is what lets the same engine back both
the TUI and the CLI, and what makes the engine testable without a terminal.

**Everything platform-specific goes behind `ICompactionBackend` or
`PhysicalSize`.** These two are the *only* places that know what OS they are on.
Consequences worth preserving:

- The whole solution builds and every test runs on Linux and macOS.
- `UnsupportedCompactionBackend` throws `PlatformNotSupportedException` rather
  than silently succeeding. A no-op "compaction" that reports success would be
  worse than an error.
- Anything that would modify a file checks `backend.IsSupported` *before* doing
  work, and surfaces `UnsupportedReason` to the user.

**Both `FolderScanner` and `CompactionEngine` expose a `SizeProbe`.** It defaults
to `PhysicalSize.Default`. Tests override it because on a platform where physical
size always equals logical size, no test could otherwise reach the interesting
paths. Do not remove this seam.

**One file at a time by default.** `CompactionEngine.Parallelism` defaults to 1
because compaction is disk-bound and parallelism makes spinning media slower.
When it *is* raised, note that the engine tracks completion per queue index, not
by a count — with several files in flight, the finished ones are not a contiguous
prefix, and a stopped run has to put back exactly the ones it did not consume.

## Windows interop

The WOF file provider is driven directly, not by shelling out to `compact.exe`.

- Declare P/Invokes with `[LibraryImport]`, not `[DllImport]`, so the marshalling
  stubs are source-generated. This requires `<AllowUnsafeBlocks>true</AllowUnsafeBlocks>`
  in `Compactor.Core.csproj`; that is the only reason it is set.
- `CompressionAlgorithm`'s numeric values **are** the
  `FILE_PROVIDER_COMPRESSION_*` constants and go straight into
  `FILE_PROVIDER_EXTERNAL_INFO_V1.Algorithm`. Renumbering them would silently
  compress with the wrong algorithm. `ConfigurationTests` pins them.
- FSCTL codes are computed with the `CTL_CODE` formula in `WofInterop` rather
  than pasted as magic numbers, so they are checkable by eye.
- `DeviceIoControl` returns `BOOL`. Check it as a `BOOL` and read
  `Marshal.GetLastWin32Error()`; do **not** treat it as an `HRESULT`. The Rust
  original did, which made `SUCCEEDED()` true for both outcomes — see
  `WindowsWofBackend.Compress` for the note. Windows can still report success
  without shrinking the file, so the engine re-measures as a backstop.
- `ERROR_COMPRESSION_NOT_BENEFICIAL` (344) is not an error. It means "remember
  this file and move on".

`PhysicalSize` uses `GetCompressedFileSizeW` on Windows and `statx` on Linux.
`statx` specifically, not `stat`: `struct statx` has a fixed, architecture-
independent layout. If the glibc symbol is missing (glibc < 2.28) it latches
`_statxUnavailable` and stops trying. Everywhere else, physical size falls back to
logical size.

## Terminal.Gui notes

The TUI targets Terminal.Gui v2 ([tui-cs/Terminal.Gui](https://github.com/tui-cs/Terminal.Gui)).
Its v2 API differs sharply from v1 and from most examples online. Things learned
the hard way, all of which have comments at the call site:

- Namespaces are split: `Terminal.Gui.App` (Application), `Terminal.Gui.ViewBase`
  (View, Pos, Dim), `Terminal.Gui.Views` (widgets), `Terminal.Gui.Drawing`
  (LineStyle), `Terminal.Gui.Input` (Key, CommandEventArgs).
- Use the **instance** model — `Application.Create()` / `app.Init()` /
  `app.Run(window)` — and reach it from inside a view via the inherited
  `View.App`. The static `Application` members are deprecated.
- `Window` derives from `Runnable`; there is no `Toplevel`. `RadioGroup` is now
  `OptionSelector`. Button clicks are the `Accepting` event; set `e.Handled`.
- `MessageBox.Query` takes an `IApplication` as its first argument.
- **`OptionSelector` couples its value to keyboard focus.** Enter on a focused
  selector selects the focused item on its way to the dialog's default button. In
  `SettingsDialog` this meant opening Settings and pressing Enter silently
  rewrote the user's algorithm to the first option. The fix is three parts: seed
  `Value` on `SubViewsLaidOut` (the widget discards a value set earlier), re-apply
  `FocusedItem` on `HasFocusChanged`, and give the Save button initial focus.
  Keep all three.
- **Do not use `Progress<T>` to report into the UI.** It captures a
  `SynchronizationContext` at construction and posts through it, which reorders
  reports relative to the task continuation — a finished scan kept saying
  "Scanning...". Use `UiProgress<T>` (in `MainWindow.cs`), which calls its handler
  inline and lets the handler marshal via `App.Invoke`. The handlers also ignore
  progress that arrives after the run's state has moved on.
- `Dialog` lays buttons out in `AddButton` order and focuses the last one, so the
  primary action is added last.
- `TextView` is marked obsolete in favour of the separate `tui-cs/Editor`
  package. It is suppressed with `#pragma warning disable CS0618` and a comment;
  a whole editor dependency is not worth one multi-line text box.

## Testing

```sh
dotnet test
```

All tests run on any platform — that is a requirement, not a coincidence.

- `Fakes/FakeCompactionBackend` records calls instead of touching files.
- `Fakes/TempTree` builds a throwaway directory and hands out a scriptable
  `SizeProbe`, which is how "this file is compressed" is simulated off Windows.
- `SynchronousProgress<T>` reports inline; `Progress<T>` in a test posts to a
  context and the reports land after the assertions.
- `GlobSetTests` reproduces the exact assertions from the Rust `config.rs` test,
  so the shipped exclusion list cannot regress.
- `ConfigurationTests.ReadsTheJsonTheRustBuildWrote` pins config compatibility
  for people upgrading. Do not change the JSON property names or the enum member
  names — serde wrote the Rust variant names, and the C# members match on purpose.

When adding a feature, add tests that would fail without it. When fixing a bug,
add the case that reproduced it — several tests here exist because a real bug got
through (`WindowsReportingSuccessWithoutShrinking_IsTreatedAsIncompressible`,
`StoppingMidRun_LeavesTheRemainderQueued`, `BlankLines_AreIgnored`).

Verifying the TUI by hand is worth doing for layout and focus changes: run it in
a real terminal, or drive it through a pty. The layout bugs found this way
(clipped status text, the settings-dialog Enter bug) were not visible in tests.

## Packaging

The tool packs as `Compactor` with command name `compactor`, following the same
approach as the Neko repo:

```xml
<PackAsTool>true</PackAsTool>
<ToolCommandName>compactor</ToolCommandName>
<PackageId>Compactor</PackageId>
```

Versioning is CalVer, `YY.M.<build>`, stamped by CI — `.devops/build-nuget.yml`
computes it from the date and the build number and passes `/p:Version=`. Do not
hard-code a version in the csproj.

`README.md` is packed as the package readme, so the `<None Include="..\..\README.md">`
item in `Compactor.csproj` must keep pointing at the repo root.

## Conventions

- Modern C#: file-scoped namespaces, primary constructors, collection
  expressions, `record` for data.
- Nullable reference types are on and nullable warnings are errors.
- XML doc comments on every public type and member.
- Comments explain *why*, especially where the code looks odd — a workaround
  without an explanation will be "cleaned up" later and the bug will come back.
- Sizes and ratios are formatted with the invariant culture (`SizeFormatter`), so
  output does not shift with the machine's locale.
- Errors during a scan are collected and reported, never thrown: one unreadable
  directory must not abort a scan of a million files.

## Changelog

Add an entry to `CHANGELOG.md` under the current CalVer version for anything
user-visible.
