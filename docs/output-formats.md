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

## Schema comparison JSON

A schema comparison (`sqlite-health compare-schema … --format json`, or **Export JSON…** in the
comparison window) has its own format and its own version:
`schemas/schema-comparison-v1.schema.json` (JSON Schema 2020-12, also printed by
`sqlite-health schema comparison`). It follows the same conventions as the report (snake_case,
enum strings, fixed property order, UTF-8 without BOM, LF, `--deterministic` leaves out
`compared_at` and `elapsed_ms`, `full_path` only on request). Top level:

```json
{
  "schema_version": "1.0",
  "kind": "schema_comparison",
  "generator": { "name": "sqlite-health-studio", "version": "0.1.0" },
  "privacy": { "contains_row_values": false, "contains_full_path": false },
  "comparison": {
    "status": "different",
    "summary": "18 differences: 9 added, 3 removed, 6 changed.",
    "left": { "file_name": "demo.sqlite", "status": "ok", "table_count": 6, … },
    "right": { "file_name": "demo-next.sqlite", "status": "ok", … },
    "counts": { "added": 9, "removed": 3, "changed": 6 },
    "differences": [
      {
        "change": "changed",
        "object_type": "column",
        "table": "members",
        "name": "email",
        "property": "not_null",
        "left": "no",
        "right": "yes",
        "description": "Column members.email: NOT NULL changed from no to yes."
      },
      …
    ],
    "notices": [ … ],
    "limits": { … }
  }
}
```

- `kind` is always `schema_comparison`; it tells a comparison from an inspection report, which has
  no `kind`.
- `status` is `identical`, `different`, `incomplete` (a time or object limit, or cancellation) or
  `unreadable` (a file could not be opened or read). Differences are listed only for `identical`
  and `different`; otherwise `left.message` and `right.message` explain what went wrong.
- `change` is `added` (only in the right-hand file), `removed` (only in the left-hand file) or
  `changed`. `object_type` is `table`, `column`, `index` (including UNIQUE constraints, named
  `UNIQUE (a, b)`), `foreign_key` (named `(a) REFERENCES parent(b)`), `view` or `trigger`.
- `table` is the table a column, index, foreign key or trigger belongs to, and `null` for tables
  and views.
- For `added` and `removed`, `property` is `null` and `right` or `left` holds the definition: the
  normalized `CREATE` statement, a column definition such as `TEXT NOT NULL DEFAULT 'active'`, or a
  foreign key clause. For `changed`, `property` names what differs and `left` and `right` hold the
  old and new value: `name` (letter case only), `kind`, `table`, `without_rowid`, `strict`,
  `primary_key`, `column_order`, `declared_type`, `not_null`, `default_value`, `generated`,
  `unique`, `columns`, `partial`, `on_update`, `on_delete`, `match`, `definition`. Missing values
  are written as `(none)`; booleans as `yes` and `no`.
- `differences` is sorted by object type (in the order above), table, name, change (removed, added,
  changed) and property (in the order above), so the same two files give byte-identical output.
- SQL text is normalized: comments removed, whitespace collapsed outside literals and quoted
  identifiers. Everything else, including literals in `DEFAULT` expressions, partial index `WHERE`
  clauses and view and trigger bodies, is kept; review it before sharing.

Versioning follows the same rules as the report: minor versions only add optional properties or
enum values; anything else gets a new schema file. Consumers should check that `kind` is
`schema_comparison` and `schema_version` starts with `1.`.

The text format (`--format text`, **Export text…**) groups the same differences under headings
(Tables, Columns, Indexes and UNIQUE constraints, Foreign keys, Views, Triggers), one line each,
with the definition or the old and new SQL indented below; control characters are escaped as in the
text report.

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
drift. The same script writes [`examples/demo-schema-diff.json`](../examples/demo-schema-diff.json)
and [`examples/demo-schema-diff.txt`](../examples/demo-schema-diff.txt), the schema comparison of
`demo.sqlite` with [`demo-next.sqlite`](../examples/demo-next.sqlite).
