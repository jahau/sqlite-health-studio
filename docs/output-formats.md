# Output formats

Inspection results are exported by `SqliteHealthStudio.Reports` from the desktop app (Export HTML…,
Export JSON…) or the CLI (`--html FILE`, `--json FILE`; a text summary always goes to standard
output).

## Content and privacy

Every format contains the same information: file name and size, side files, SQLite version, header
fields, PRAGMA values, the result and messages of the integrity check, table and index metadata
(names, kinds, column counts, key columns, `CREATE INDEX` statements, row counts, sizes when
available), foreign key definitions and violation **counts**, page and freelist statistics,
observations with their evidence, notes, and the limits used.

Exports never contain row values: the inspector does not read any. Things to be aware of before
sharing one:

- schema names and `CREATE INDEX` statements are included; a partial index's `WHERE` clause can
  contain literals;
- SQLite's integrity messages can name rowids and page numbers;
- the absolute path of the database is omitted unless you ask for it (`--include-full-path`, or
  "Full path in exports" in the app); the file name is always included.

## JSON

`schemas/report-v1.schema.json` (JSON Schema 2020-12, also printed by `sqlite-health schema`)
describes the format. Top level:

```json
{
  "schema_version": "1.0",
  "generator": { "name": "sqlite-health-studio", "version": "0.1.0" },
  "privacy": { "contains_row_values": false, "contains_full_path": false },
  "inspection": { "status": "problems", "summary": "…", "integrity": { … }, "schema": { … }, … }
}
```

- Property names are `snake_case`; enum values are `snake_case` strings (`not_supported`,
  `timed_out`, …).
- Property order is fixed. Arrays are sorted: tables and indexes by name, foreign keys by table and
  id, observations by rule id and subject, notices by severity and code, size breakdown by size.
- UTF-8 without BOM, LF newlines, final newline.
- `inspected_at` and all `elapsed_ms` fields are omitted with `--deterministic`, which makes two
  exports of the same file byte-identical (the committed examples use it). `full_path` is present
  only when requested.

### Versioning

`schema_version` is independent of the application version.

- **Minor versions (`1.x`)** only add optional properties or enum values. Consumers of `1.0` keep
  working if they ignore unknown properties.
- **A major version** (removing or renaming a property, changing a type or meaning) gets a new schema
  file; `report-v1.schema.json` stays unchanged.

Consumers should check that `schema_version` starts with `1.`.

## HTML

One self-contained file: inline CSS (light and dark), no JavaScript, no images, no fonts or other
external requests, and a Content-Security-Policy (`default-src 'none'; style-src 'unsafe-inline'`)
that would block them anyway. Every value from the database is HTML-escaped, so a table named
`<script>` shows up as text.

## Text

A short summary for terminals and CI logs. Control characters and bidirectional-formatting
characters in names are escaped (`\u001b`), so a crafted name cannot inject terminal escape
sequences or reorder the output.

## Examples

[`examples/demo-report.json`](../examples/demo-report.json),
[`examples/demo-report.html`](../examples/demo-report.html) and
[`examples/demo-report.txt`](../examples/demo-report.txt) are generated from
[`examples/demo.sqlite`](../examples/demo.sqlite) by `scripts/update-examples.sh`; CI fails if they
drift.
