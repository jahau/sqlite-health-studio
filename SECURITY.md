# Security and privacy

## Design boundaries

sqlite-health-studio treats the inspected database as untrusted input and as someone else's data:

- **Never writes to the database.** The file is opened with `SQLITE_OPEN_READONLY` through a
  `file:…?mode=ro` URI, the connection runs with `PRAGMA query_only=ON`, and checkpoint-on-close is
  disabled. Details and the full list of layers: [docs/read-only.md](docs/read-only.md).
- **No maintenance or repair commands.** The tool never runs `VACUUM`, `REINDEX`, `ANALYZE`,
  `PRAGMA optimize`, checkpoints, migrations, `.recover` or any other repair. Observations explain;
  they do not change anything.
- **Statement allowlist and authorizer.** Every statement must match a fixed allowlist before it is
  prepared, and a SQLite authorizer denies every action except reads, an allowlist of read-only
  PRAGMAs (with no assignments) and transaction control. Tests prove that writes are refused even
  when the allowlist is bypassed.
- **No extension loading, no untrusted schema code.** Extension loading is disabled through both the
  API and `SQLITE_DBCONFIG_ENABLE_LOAD_EXTENSION`; `load_extension()` is also denied by the
  authorizer. Defensive mode is on, `trusted_schema` is off, and triggers and views are disabled
  on the inspection connection.
- **Bounded work.** The integrity check, row counts, foreign key check and size breakdown each have
  a time limit (enforced with `sqlite3_interrupt`), the integrity check and foreign key check have
  row limits, schema reads are capped, and every step can be cancelled.
- **No row values in reports.** The inspector never reads row values: it reads schema metadata,
  counts and page statistics. Exported reports contain schema names (tables, columns, indexes),
  `CREATE INDEX` statements, counts and statistics. SQLite's integrity messages can name rowids and
  page numbers. Foreign key violations are reported as counts only. The absolute path is left out
  unless you ask for it.
- **Escaped output.** HTML reports escape every value, contain no scripts, load nothing external
  and carry a restrictive Content-Security-Policy. The text output escapes control and
  bidirectional-formatting characters, so a crafted table name cannot forge terminal output.
- **No network access and no telemetry** in the application. See the development section of the
  README for build-time telemetry of the .NET SDK and Avalonia, and how CI opts out.

## What it cannot protect against

- **Side files.** For a WAL-mode database SQLite may create `-wal` and `-shm` files next to the
  database and updates the shared-memory index in `-shm`, even on a read-only connection. The main
  file and the `-wal` content are not modified. See [docs/read-only.md](docs/read-only.md).
- **Bugs in SQLite** when reading a maliciously crafted file. The inspector uses the SQLite build
  bundled with `SQLitePCLRaw.lib.e_sqlite3`, keeps it updated through Dependabot, and enables
  defensive mode, but a parser bug in SQLite itself could still affect the process. Inspect files
  from untrusted sources on a copy, in a sandbox if it matters.
- **Schema names are data.** Table, column and index names, and the expressions in
  `CREATE INDEX … WHERE …`, are included in reports. If those are sensitive, do not share reports.

## Reporting a vulnerability

Please report security issues privately through
[GitHub Security Advisories](https://github.com/jahau/sqlite-health-studio/security/advisories/new)
rather than in a public issue.
