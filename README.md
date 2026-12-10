# sqlite-health-studio

[![CI](https://github.com/jahau/sqlite-health-studio/actions/workflows/ci.yml/badge.svg)](https://github.com/jahau/sqlite-health-studio/actions/workflows/ci.yml)

A cross-platform desktop application (C# and Avalonia) that inspects a SQLite database **read-only**
and explains its health: integrity and quick checks, tables and indexes, foreign key consistency,
page and freelist statistics, size by table and index where the SQLite build supports it, and
conservative index observations that show the rule and the evidence behind each one. Results can be
exported as self-contained HTML or versioned JSON, without row values.

![Summary of the demo database](docs/screenshots/summary.png)

- **Read-only, defence in depth.** `mode=ro`, `PRAGMA query_only`, extension loading disabled,
  checkpoint-on-close disabled, an authorizer and a statement allowlist. It never runs `VACUUM`,
  `REINDEX`, `ANALYZE`, checkpoints, migrations or repairs. Tests prove the file's bytes and
  modification time are unchanged, including for a WAL database with an active writer.
- **Explainable.** Every finding names its check or rule, the evidence, and why it may not apply.
  Index observations are prompts for a review, never "drop this index".
- **Graceful.** Locked, malformed, truncated, encrypted, empty and non-SQLite files produce a clear
  explanation instead of an exception.
- **Bounded.** Time and row limits on every expensive step, and a Cancel button that interrupts the
  running SQLite statement.
- **Private by default.** Reports contain schema names, counts and statistics, never row values, and
  only the file name unless you ask for the full path.

## How it compares

| Tool | What it is | Difference |
|---|---|---|
| `sqlite3_analyzer` | CLI from the SQLite project: detailed space usage per table and index | Command line, text output, needs its own SQLite build with dbstat; no integrity, foreign key or index review. |
| `PRAGMA integrity_check` / `sqlite3` shell, checkfreelist extension | Built-in checks | Raw output to interpret yourself; the `checkfreelist` extension needs extension loading. |
| [DB Browser for SQLite](https://sqlitebrowser.org/) | General-purpose GUI editor | Browses and edits data and runs arbitrary SQL; it is not limited to read-only diagnostics and does not explain findings. |
| FQLite | Forensic GUI that recovers deleted records | Reads and shows record contents, including deleted ones; different purpose. |
| **sqlite-health-studio** | Read-only health diagnostics in a GUI, plus a small CLI | Never writes, never shows row values in reports, explains each finding. Less detail on space usage than `sqlite3_analyzer`, and no data browsing or editing. |

## Installation

### Prebuilt binaries

Each [release](https://github.com/jahau/sqlite-health-studio/releases) has self-contained
binaries (no .NET installation needed) and a `SHA256SUMS` file:

| Platform | Archive |
| --- | --- |
| Windows x86-64 | `sqlite-health-studio-0.1.0-windows-x64.zip` |
| Linux x86-64 (glibc) | `sqlite-health-studio-0.1.0-linux-x64.tar.gz` |
| macOS Apple silicon (arm64) | `sqlite-health-studio-0.1.0-macos-arm64.tar.gz` |

Each archive contains a folder `sqlite-health-studio-0.1.0/` with the desktop app
(`SqliteHealthStudio`, `SqliteHealthStudio.exe` on Windows), the CLI (`sqlite-health`), the .NET
runtime and libraries they share, `LICENSE`, this README and `THIRD-PARTY-NOTICES.txt` (the
licences and copyright notices of the .NET runtime, Avalonia, SkiaSharp, HarfBuzzSharp, ANGLE,
SQLite and the other bundled components). Keep the files together; to use the CLI from anywhere,
put the folder on your `PATH`.

Check the download first. In the directory that contains the archive and `SHA256SUMS`:

```console
sha256sum --check --ignore-missing SHA256SUMS        # Linux
shasum -a 256 --check --ignore-missing SHA256SUMS    # macOS
```

On Windows (PowerShell), compare the output of
`(Get-FileHash sqlite-health-studio-0.1.0-windows-x64.zip -Algorithm SHA256).Hash` with the line
for that file in `SHA256SUMS` (Get-FileHash prints upper case; the comparison is
case-insensitive).

The binaries are built by this repository's CI from the release commit and are **not
code-signed**. Windows SmartScreen may warn on first start. macOS marks downloaded files as
quarantined and Gatekeeper refuses to open unsigned programs; after verifying the checksum, remove
the attribute from the unpacked folder and start the app from Terminal (there is no `.app`
bundle):

```console
xattr -dr com.apple.quarantine sqlite-health-studio-0.1.0
./sqlite-health-studio-0.1.0/SqliteHealthStudio
```

On Linux, Avalonia needs X11 or XWayland and the usual font libraries (`libfontconfig1`,
`libice6`, `libsm6` on Debian and Ubuntu); the CLI needs none of them.

### From source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download):

```console
git clone --branch v0.1.0 https://github.com/jahau/sqlite-health-studio.git
cd sqlite-health-studio
dotnet run --project src/SqliteHealthStudio.App -c Release
dotnet run --project src/SqliteHealthStudio.App -c Release -- examples/demo.sqlite   # open a file directly
```

Leave out `--branch v0.1.0` to build the latest commit on `main`.

## Using the app

1. **Open database…** picks a file. It is inspected immediately, on a background thread.
2. The toolbar options choose the integrity check (full `integrity_check`, faster `quick_check`, or
   none), the maximum number of integrity messages, the time limit for each expensive check, and
   whether to count rows and measure sizes. **Inspect again** reruns with new options; **Cancel**
   stops the running check and keeps partial results.
3. The tabs show the results; **Export HTML…** and **Export JSON…** save a report.

| | |
|---|---|
| ![Tables and indexes](docs/screenshots/tables.png) | ![Observations](docs/screenshots/observations.png) |
| ![Foreign keys](docs/screenshots/foreign-keys.png) | ![Pages and size](docs/screenshots/storage.png) |

The screenshots are real: `tools/SqliteHealthStudio.DevTools` renders the application window with
Avalonia's headless platform and Skia while it inspects [examples/demo.sqlite](examples/demo.sqlite),
and saves each tab as PNG (`sh scripts/update-demo.sh`).

## Demo database

[examples/demo.sqlite](examples/demo.sqlite) is a small synthetic lending-library database built
by `tools/SqliteHealthStudio.DevTools` from SQL in
[DemoDatabase.cs](tools/SqliteHealthStudio.DevTools/DemoDatabase.cs). All values are generated
("Member 0001", `member0001@example.invalid`). It contains, on purpose, three foreign key
violations, a duplicate index, a prefix-redundant index, a foreign key without an index, a table
without a primary key and free pages. Example reports:
[HTML](examples/demo-report.html), [JSON](examples/demo-report.json), [text](examples/demo-report.txt).

## Command line

The same engine runs headless:

```console
$ dotnet run --project src/SqliteHealthStudio.Cli -c Release -- examples/demo.sqlite --html report.html --json report.json
sqlite-health-studio 0.1.0 (SQLite 3.54.1)
File: demo.sqlite (2.2 MiB)
Status: Problems found
...
```

Options: `--quick`, `--no-integrity`, `--max-errors N`, `--time-limit SECONDS`, `--no-row-counts`,
`--no-size-breakdown`, `--busy-timeout SECONDS`, `--no-snapshot`, `--immutable`,
`--include-full-path`, `--deterministic`; `sqlite-health schema` prints the JSON schema. Exit
codes: `0` no problems, `1` problems found, `2` usage error, `3` could not inspect.

## What it checks

Details, SQL and limits for each check: [docs/diagnostics.md](docs/diagnostics.md).

| Area | Source | Bounded by |
|---|---|---|
| File header, side files | first 100 bytes of the file | – |
| Integrity | `PRAGMA integrity_check(N)` or `quick_check(N)` | N messages, time limit |
| Tables and indexes | `sqlite_schema`, `table_list`, `table_xinfo`, `index_list`, `index_xinfo`, `foreign_key_list` | object limit |
| Row counts | `SELECT COUNT(*)` per ordinary table | shared time budget |
| Foreign keys | `PRAGMA foreign_key_check` per table | rows per table, time limit |
| Pages and freelist | `page_size`, `page_count`, `freelist_count`, `auto_vacuum`, header | – |
| Size by table and index | `dbstat` virtual table, **only if compiled in** | time limit |
| Observations | rules `SHS-IDX-001` … `SHS-STO-001` on the collected metadata | – |

**Size by table and index is not available with the bundled SQLite.** Microsoft.Data.Sqlite ships
SQLite through `SQLitePCLRaw.bundle_e_sqlite3`, and that build (the `SQLite` 3.54.1 package used by
SQLitePCLRaw 3.0.5) is compiled
without `SQLITE_ENABLE_DBSTAT_VTAB`. The app checks `PRAGMA compile_options` (and probes for
`dbstat`) and then shows "Not supported by this SQLite build" instead of estimating. Page and
freelist totals are exact either way. A test fails if a dependency update starts including
`dbstat`, so this paragraph stays true.

## WAL, locks and concurrent access

Short version (full explanation: [docs/read-only.md](docs/read-only.md)):

- A WAL database is read together with its `-wal` file, so recent commits are included; the tool
  never checkpoints. Even a read-only connection needs the `-shm` file and may create empty `-wal`
  and `-shm` files next to the database; the main file and `-wal` content are never modified.
- On read-only media a WAL database can only be opened if its `-wal` and `-shm` files exist, or with
  the **immutable** option (`--immutable`), which ignores the `-wal` file and takes no locks.
- By default all checks run in **one read transaction** (a consistent snapshot). In rollback-journal
  mode that makes other writers wait until the inspection finishes; in WAL mode writers continue but
  checkpoints cannot pass the snapshot. Changes committed after the start are not included.
- A database locked by a writer is reported as locked after the busy timeout (2 s by default). A hot
  rollback journal cannot be recovered read-only and is reported as such.

## Reports

HTML, JSON and text formats, privacy notes and the JSON versioning policy:
[docs/output-formats.md](docs/output-formats.md). JSON reports validate against
[schemas/report-v1.schema.json](schemas/report-v1.schema.json) (`schema_version` `1.0`).

## Architecture

| Project | Role |
|---|---|
| `src/SqliteHealthStudio.Core` | Inspection: read-only session, allowlist, checks, observations. Depends only on Microsoft.Data.Sqlite. |
| `src/SqliteHealthStudio.Reports` | HTML, JSON and text writers. Depends only on Core. |
| `src/SqliteHealthStudio.App` | Avalonia 12 desktop UI (MVVM with CommunityToolkit.Mvvm). Presentation only. |
| `src/SqliteHealthStudio.Cli` | `sqlite-health` headless entry point. |
| `tests/SqliteHealthStudio.Tests` | Engine, read-only, limits, report and CLI tests with fixtures generated at run time. |
| `tests/SqliteHealthStudio.App.Tests` | The real window on Avalonia's headless platform with Skia. |
| `tools/SqliteHealthStudio.DevTools` | Builds the demo database and renders the screenshots. |

## Limitations

- No per-table sizes with the bundled SQLite (see above).
- Index observations skip partial and expression indexes, and cannot know the application's
  queries: they are prompts, not conclusions.
- Encrypted databases (SQLCipher and similar) are reported as "not a SQLite database".
- Row counts and integrity checks on very large databases can take minutes; the defaults stop them
  at the time limit and say so.
- Only the `main` database is inspected; attached databases are out of scope.
- The UI is English-only and has a light theme only.

## Security and privacy

See [SECURITY.md](SECURITY.md).

## Development

```console
dotnet build -warnaserror
dotnet test
dotnet format --verify-no-changes
sh scripts/update-examples.sh   # after changing report output
sh scripts/update-demo.sh       # rebuild the demo database, examples and screenshots
bash scripts/third-party-notices.sh notices/THIRD-PARTY-NOTICES.txt   # after a restore; needs Python 3.8+
```

Release archives are built by CI (`release build`, `third-party notices` and `package release
archives` jobs in [ci.yml](.github/workflows/ci.yml)); `scripts/package-release.sh` packages them
reproducibly and writes `SHA256SUMS`.

Telemetry: `dotnet test` (Microsoft.Testing.Platform) and the .NET SDK can send usage telemetry,
and Avalonia's build tooling (`Avalonia.BuildServices`) sends anonymous build-time telemetry. Set
`DOTNET_CLI_TELEMETRY_OPTOUT=1`, `TESTINGPLATFORM_TELEMETRY_OPTOUT=1` and
`AVALONIA_TELEMETRY_OPTOUT=1` to opt out (CI does). The application itself makes no network
requests. Contributing guidelines: [CONTRIBUTING.md](CONTRIBUTING.md). Dependencies and licences:
[docs/license-review.md](docs/license-review.md).

## License

[MIT](LICENSE). Third-party components are listed with their licences in
[docs/license-review.md](docs/license-review.md).
