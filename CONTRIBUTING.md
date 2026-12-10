# Contributing

Thanks for helping. Issues and pull requests are welcome.

## Ground rules

- **The inspected database is read-only, always.** A change must not add a code path that writes to
  the database, runs maintenance (`VACUUM`, `REINDEX`, `ANALYZE`, `PRAGMA optimize`, checkpoints)
  or repairs anything. New SQL goes into `src/SqliteHealthStudio.Core/Sql/Statements.cs`, the only
  place the allowlist accepts statements from; new PRAGMAs also need an authorizer entry in
  `ReadOnlySession`. Add a test that proves the database bytes and modification time are unchanged.
- **No row values in reports.** The inspector reads schema metadata, counts and statistics only.
  Do not add sampling of values without an explicit, off-by-default option, a privacy note in the
  report and tests.
- **Observations must be explainable.** Each rule has an id (`SHS-…`), states its evidence and a
  caveat, and is phrased as something to review, never as an instruction ("drop this index").
  Document new rules in [docs/diagnostics.md](docs/diagnostics.md).
- **Keep the layers apart.** `SqliteHealthStudio.Core` has no UI dependency; `Reports` depends only
  on Core; the Avalonia app only presents.
- **Every expensive step is cancellable and bounded** (time limit and, where rows are read, a row
  limit).

## Development

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```console
dotnet build -warnaserror
dotnet test
dotnet format --verify-no-changes
sh scripts/update-examples.sh    # after changing report output
sh scripts/update-demo.sh        # after changing the demo database or the UI (rebuilds screenshots)
```

Tests generate their fixtures (healthy, empty, malformed, locked, large and WAL databases) in a
temporary directory at run time; nothing but the small synthetic demo database is committed. UI tests
run the real window on Avalonia's headless platform.

## Changes to the JSON report

Follow [docs/output-formats.md](docs/output-formats.md): minor schema versions only add optional
fields; anything else is a new major version and a new schema file.

## Commits and pull requests

Small, focused commits with a conventional prefix (`feat:`, `fix:`, `docs:`, `test:`, `build:`,
`ci:`). Update `CHANGELOG.md` under `[Unreleased]`. CI must pass on Linux, Windows and macOS.

By contributing you agree that your contribution is licensed under the [MIT licence](LICENSE).
