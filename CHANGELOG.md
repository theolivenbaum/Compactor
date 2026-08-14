# Changelog

Compactor uses Calendar Versioning: `YY.M.<build>`.

The pre-1.0 history of the Rust implementation is kept in
[`.reference/rust/CHANGELOG.md`](.reference/rust/CHANGELOG.md).

## [26.8] — unreleased

Complete rewrite in C# / .NET 10. The Rust sources move to `.reference/rust/`.

### Added

- **Terminal user interface**, built on [Terminal.Gui] v2, replacing the embedded
  web view. Folder picker, live summary table, progress, pause/resume/stop, and a
  settings dialog with validation.
- **A real command line** — `analyse`, `compress`, `expand`, `status`, and
  `config` subcommands, so compaction can run from a script or a scheduled task.
  This was impossible with the original GUI.
- **`--dry-run`**, which scans and reports what would happen without touching
  anything.
- **`--parallel`**, compacting several files at once. Defaults to 1, since
  compaction is disk-bound and parallelism hurts on spinning media.
- **`config forget-incompressible`**, to clear the remembered-incompressible cache
  and retry those files.
- **Cross-platform analysis.** Scanning, estimation, and reporting run wherever
  .NET 10 does; on Linux, on-disk sizes come from `statx`, so sparse and
  compressed files are measured correctly. Compaction itself still requires
  Windows 10 or later, and Compactor says so plainly instead of doing nothing.
- Packaged and published as a .NET tool: `dotnet tool install --global Compactor`.

### Changed

- **`DeviceIoControl`'s result is checked correctly.** The Rust build read the
  returned `BOOL` as an `HRESULT`, so `SUCCEEDED()` was true whether the call
  worked or not; it inferred failure by re-measuring the file. Compactor now
  distinguishes success, `ERROR_COMPRESSION_NOT_BENEFICIAL`, and real errors
  directly — and still re-measures, because Windows genuinely does report success
  without shrinking anything.
- **Exclusion patterns match case-insensitively.** `*.jpg` not excluding
  `PHOTO.JPG` on a case-insensitive filesystem was a bug. `/` and `\` are also
  now equivalent in patterns and paths.
- **More attributes are skipped**: encrypted, sparse, offline, and reparse points,
  in addition to read-only, system, temporary, and already-compressed.
- Settings are saved through a temporary file, so an interrupted write cannot
  truncate an existing `config.json`.
- Scan errors are collected and summarised rather than printed as they occur; one
  unreadable directory no longer floods the output.
- Settings and cache now live under `%APPDATA%\Compactor` and
  `%LOCALAPPDATA%\Compactor` (XDG directories elsewhere), rather than under a
  vendor subdirectory.

### Fixed

- Blank lines in the exclusion list are ignored. Previously a blank pattern
  compiled to something that matched every path, excluding the entire folder.
- A stopped compaction run puts every unprocessed file back in its queue, so
  starting again resumes exactly where it left off.
- The savings figure is measured before the work queue is drained. Reading it
  afterwards inverted the sign, reporting a successful compaction as a loss.
- Timestamps are restored through the open file handle rather than by path.

### Compatibility

- **`config.json` is read as-is** from the Rust build — the JSON property names
  and algorithm names are unchanged.
- **The incompressible-path cache is not compatible.** It now hashes with
  XxHash128 rather than SipHash-2-4, so it uses a different filename
  (`incompressible.xxh128.dat`) instead of silently misreading the old file. The
  first run after upgrading re-checks those files.

[Terminal.Gui]: https://github.com/tui-cs/Terminal.Gui
