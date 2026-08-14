# Compactor

**A terminal interface to Windows filesystem compression.**

Windows 10 and later ship a fast, modern compression system — XPRESS and LZX via
the Windows Overlay Filesystem — but expose it only through `compact.exe`.
Compactor puts a real interface on it: point it at a folder, see what will
compress and what will not, and watch the on-disk figure come down.

```
╭┤Compactor 26.8.1 — ^Q to quit├─────────────────────────────────────────────────╮
│ Folder: D:\Games\Stellaris                                          ⟦ Browse ⟧ │
│                                                                                │
│ ┌┤Summary├───────────────────────────────────────────────────────────────────┐ │
│ │Group        Files  Logical    On disk    Ratio  Saved                      │ │
│ │────────────────────────────────────────────────────────────────────────────│ │
│ │Compressible 1,204  7.76 GiB   7.76 GiB   1.00x  0 B                        │ │
│ │Compressed   3,891  4.02 GiB   2.41 GiB   0.60x  1.61 GiB                   │ │
│ │Skipped        212  1.31 GiB   1.31 GiB   1.00x  0 B                        │ │
│ │Total        5,307  13.09 GiB  11.48 GiB  0.88x  1.61 GiB                   │ │
│ └────────────────────────────────────────────────────────────────────────────┘ │
│                                                                                │
│ ████████████████████████████████████                              62.3%        │
│ Compacting 749/1,204: common/buildings/00_buildings.txt                        │
│                                                                                │
│ ^O folder   ^R re-analyse   ^P pause/resume   Esc stop   ^Q quit               │
│ ⟦ Analyse ⟧ ⟦ Compact ⟧ ⟦ Expand ⟧ ⟦ Pause ⟧ ⟦ Stop ⟧ ⟦ Settings ⟧             │
╰────────────────────────────────────────────────────────────────────────────────╯
```

This is a .NET 10 rewrite of [Freaky/Compactor], which was written in Rust with an
embedded web view. The Rust sources are kept for reference under
[`.reference/rust/`](.reference/rust/).

## Install

```sh
dotnet tool install --global Compactor
```

Then:

```sh
compactor                       # open the terminal interface
compactor --path D:\Games       # open it with a folder already selected
```

Requires the [.NET 10 SDK or runtime](https://dotnet.microsoft.com/download).

## Command line

The interface is the default, but every operation is scriptable — which the
original GUI could not do at all.

```sh
compactor analyse  D:\Games\Stellaris          # report only, changes nothing
compactor compress D:\Games\Stellaris          # compact everything eligible
compactor compress D:\Games -a LZX -j 4        # LZX, four files at a time
compactor compress D:\Games --dry-run          # scan and report what would happen
compactor expand   D:\Games\Stellaris          # undo compaction
compactor status                               # can this machine compact at all?
compactor config show                          # print settings and their location
compactor config set --algorithm XPRESS16K
compactor config forget-incompressible         # retry files previously skipped
```

| Option | Meaning |
|-|-|
| `-a`, `--algorithm` | `XPRESS4K`, `XPRESS8K` (default), `XPRESS16K`, `LZX` |
| `-j`, `--parallel` | Files in flight at once. `1` (default) suits spinning disks; raise it for an SSD |
| `-n`, `--dry-run` | Scan and report, change nothing |
| `--no-estimate` | Skip the compressibility estimate and hand every file to Windows |
| `--decimal` | Report kB/MB instead of KiB/MiB |
| `-v`, `--verbose` | List individual files and every error |
| `-q`, `--quiet` | Suppress progress and summaries; errors still go to stderr |

Exit codes: `0` success, `1` usage error, `2` compaction unavailable on this
platform, `3` ran but some files failed, `130` interrupted.

## How it works

Compactor sorts every file in a folder into one of three buckets:

- **Compressible** — eligible, not yet compacted.
- **Compressed** — already occupies less disk than its length.
- **Skipped** — excluded by pattern, under 4 KiB, read-only, system, sparse,
  encrypted, or already known to be incompressible.

Then, for each compressible file, it takes an exclusive lock, samples a few
blocks through LZ4 to guess whether compression will achieve anything, and — if
it looks worthwhile — issues `FSCTL_SET_EXTERNAL_BACKING` against the file
handle. Timestamps are restored afterwards so backup tools do not see a change.

Three things make this fast on a large folder:

- **Directory pruning.** An excluded directory is never opened, so scanning
  `C:\` does not walk `C:\Windows` at all.
- **Compresstimation.** A large incompressible file is rejected in milliseconds
  from a sampled fraction of its bytes, instead of tying up the disk while
  Windows compresses and then discards the whole thing.
- **An incompressible-file cache.** Paths Windows declined are remembered, so
  re-running over a folder skips them immediately.

### Exclusions

The default list covers system locations (`*:\Windows*`,
`*:\System Volume Information*`, `*:\$*`) and formats that are already
compressed — video, audio, archives, Office documents. Patterns support `*`,
`?`, `[abc]`, `[a-z]`, `[!abc]`, and `{a,b}`; `*` crosses directory separators.
Edit them in Settings, or in `config.json`.

Settings and cache live in:

| | Windows | Linux / macOS |
|-|-|-|
| Settings | `%APPDATA%\Compactor\config.json` | `$XDG_CONFIG_HOME/Compactor/config.json` |
| Cache | `%LOCALAPPDATA%\Compactor\cache\` | `$XDG_CACHE_HOME/Compactor/` |

## Caveats

**Compaction is Windows-only.** It needs the Windows Overlay Filesystem, so
`compress` and `expand` require Windows 10 or later. Everything else —
scanning, estimation, reporting, the whole interface — runs anywhere .NET 10
does; `compactor analyse` is genuinely useful on Linux, where on-disk sizes come
from `statx` and sparse files show up correctly. On other platforms Compactor
tells you compaction is unavailable rather than silently doing nothing.

**Compact files that rarely change.** Any write uncompresses the file in its
entirety, and merely opening one for writing blocks until that finishes. Good for
game installs, SDKs, and build outputs; bad for databases, logs, and VM images.

**Make backups.** This is a tool for compressing replaceable software, not
precious files. Compactor takes an exclusive lock before touching a file, so an
application holding it open will block Compactor rather than race it — but the
warranty disclaimer in [LICENSE](LICENSE) means what it says.

**Permissions.** Compactor does not elevate itself. Protected files need an
elevated shell; unreadable paths are counted and reported rather than aborting
the scan.

## Differences from the Rust original

Behaviour is deliberately the same where it was right, and deliberately
different where it was not:

- **`DeviceIoControl`'s return value is checked properly.** The Rust build read
  the `BOOL` as an `HRESULT`, which made `SUCCEEDED()` true for both success and
  failure; it recovered by re-measuring the file afterwards. Compactor now asks
  Windows directly, and still re-measures as a backstop, because Windows really
  does sometimes report success without shrinking anything.
- **Exclusion matching is case-insensitive.** `*.jpg` failing to exclude
  `PHOTO.JPG` on a case-insensitive filesystem was a bug.
- **More attributes are skipped**: encrypted, sparse, offline, and reparse
  points join read-only, system, temporary, and already-compressed.
- **Optional parallelism** (`-j`), which was on the original's wishlist.
- **A real command line**, so compaction can run from a script or a scheduled
  task.
- **Blank lines in the exclusion list are ignored** rather than compiling to a
  pattern that matches every path.
- **The incompressible cache uses XxHash128, not SipHash-2-4**, and therefore
  lives under a different filename. `config.json` *is* compatible — an existing
  settings file is read as-is.

## Building

```sh
dotnet build                    # everything
dotnet test                     # 109 tests
dotnet run --project src/Compactor -- analyse .
dotnet pack src/Compactor -c Release -o ./artifacts
```

Layout:

```
src/Compactor.Core/     scanning, estimation, WOF interop, config, jobs
src/Compactor/          the dotnet tool: System.CommandLine CLI + Terminal.Gui TUI
src/Compactor.Tests/    xUnit tests
.reference/rust/        the original Rust implementation, for reference
```

See [CLAUDE.md](CLAUDE.md) for the design notes and conventions.

## Credits

Originally written by [Thomas Hurst](https://hur.st/) as [Freaky/Compactor].
The terminal interface is built with [Terminal.Gui](https://github.com/tui-cs/Terminal.Gui).

MIT licensed — see [LICENSE](LICENSE).

[Freaky/Compactor]: https://github.com/Freaky/Compactor
