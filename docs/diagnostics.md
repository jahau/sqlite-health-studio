# Diagnostics

What each check does, which SQL it runs, how it is bounded, and how to read the result. Every
statement listed here is in the allowlist in `src/SqliteHealthStudio.Core/Sql/Statements.cs`.

## Statuses

| Status | Meaning |
|---|---|
| OK | The check ran and found nothing to report. |
| Info | The check ran; there is something worth reading, nothing is wrong. |
| Warning | Something deserves attention (for example a schema read stopped at its limit). |
| Problem | A defect: integrity errors, foreign key violations or foreign key definitions that cannot be checked. |
| Skipped | Turned off in the options, or an earlier step failed. |
| Not supported | This SQLite build lacks the feature (for example `dbstat`). The tool does not guess. |
| Time limit reached | The check was interrupted at its time limit; results are partial. |
| Cancelled | You cancelled the inspection. |
| Failed | SQLite returned an error; the message explains it. |

The overall verdict is **Problems found** if any check found a problem, **Incomplete** if a check did
not finish, **Healthy, with observations to review** if there are "Consider" observations, otherwise
**Healthy**. A file that cannot be opened is **Could not be inspected**, with the reason.

## File and header

Before SQLite is involved, the first 100 bytes are read directly: magic string, page size, file
format (rollback journal or WAL), reserved bytes, change counter, in-header page count, freelist,
schema format, text encoding, `user_version`, `application_id` and the SQLite version that last wrote
the file. A file that does not start with `SQLite format 3\0` is reported as "not a SQLite 3
database" (it may be encrypted, for example with SQLCipher), a file shorter than the header as
truncated, and a 0-byte file as an empty database. `-wal`, `-shm` and `-journal` files are listed.

## Opening

See [read-only.md](read-only.md). Errors are translated: locked (`SQLITE_BUSY`), malformed
(`SQLITE_CORRUPT`), not a database (`SQLITE_NOTADB`), cannot open (`SQLITE_CANTOPEN`, with the WAL
explanation), hot journal (`SQLITE_READONLY_ROLLBACK`), WAL index not writable
(`SQLITE_READONLY_CANTINIT` and related).

## Integrity

- **Full:** `PRAGMA integrity_check(N)` checks the b-tree structure of every table and index, that
  index entries match table rows, and `UNIQUE`, `CHECK` and `NOT NULL` constraints.
- **Quick:** `PRAGMA quick_check(N)` checks the structure only, and is much faster on large files.
- `N` (default 100, 1–10000) caps the number of messages. If exactly `N` come back, the report says
  there may be more.
- Time limit (default 120 s): the statement is interrupted with `sqlite3_interrupt` and reported as
  "Time limit reached".
- Messages come from SQLite verbatim. They name tables, indexes, pages and rowids, not values.
- If the file is so damaged that the check cannot finish, that is reported as a problem.

## Tables and indexes

`sqlite_schema` (capped at 100,000 objects), `PRAGMA table_list` (falls back to the `CREATE`
statements if a virtual table's module is missing), and for each table `pragma_table_xinfo`,
`pragma_index_list`, `pragma_index_xinfo` and `pragma_foreign_key_list`. Reported per table: kind
(table, virtual, shadow, internal), `WITHOUT ROWID`, `STRICT`, column count, primary key, whether an
`INTEGER PRIMARY KEY` aliases the rowid, index and foreign key counts, size (with `dbstat`) and row
count.

**Row counts** use `SELECT COUNT(*) FROM main."table"` for ordinary tables (not virtual tables),
within one shared time budget (default 30 s). Counts are numbers; no rows are returned. Tables not
reached in time show "time limit".

## Foreign keys

`PRAGMA foreign_key_check("table")` for each table that declares foreign keys. It works whether or
not applications enable enforcement (`PRAGMA foreign_keys` is a per-connection setting that the file
does not record). Results are **counts per child table, parent table and foreign key id**; rowids
are not kept. Reading stops after 10,000 rows per table (shown as "10,000+"), and the whole check has
a time limit (default 60 s).

A definition whose parent columns are not the parent's primary key or covered by a `UNIQUE` index
makes SQLite fail with "foreign key mismatch". That is reported as a definition that cannot be
checked: with enforcement on, every write to that table would fail.

## Pages and size

`PRAGMA page_size`, `page_count`, `freelist_count`, `auto_vacuum`, `journal_mode` and `encoding`
give exact totals. The **size by table and index** uses the `dbstat` virtual table
(`SELECT name, COUNT(*), SUM(pgsize), SUM(payload), SUM(unused), SUM(ncell) FROM dbstat('main') GROUP BY name`),
which walks every page, within a time limit (default 60 s). It is available only when SQLite was
compiled with `SQLITE_ENABLE_DBSTAT_VTAB`; the tool checks `PRAGMA compile_options` and otherwise
reports "Not supported by this SQLite build" instead of estimating. The SQLite bundled through
`SQLitePCLRaw.bundle_e_sqlite3` includes it (a test fails if a dependency update removes it). Pages
that belong to no b-tree (freelist, pointer-map and lock-byte pages) are shown as unattributed.

## Observations

Observations are prompts for a review, not instructions. Each one has a rule id, the evidence it
used and a caveat explaining why it may not apply. The rules are deliberately conservative:
partial indexes and indexes on expressions are excluded from the index comparisons, because
comparing them correctly needs a full SQL parser.

| Rule | Severity | Fires when | Why it may not matter |
|---|---|---|---|
| `SHS-IDX-001` | Consider | Two indexes on a table have the same key columns, order, direction and collation. The plain non-unique one is named as the likelier candidate. | Both may enforce constraints; one may be named in `INDEXED BY`. Automatic indexes can only go with a table change. |
| `SHS-IDX-002` | Consider | A non-unique, non-partial index's key columns are the leading columns of another index. | The shorter index is smaller; the planner may prefer it for scans. Check `EXPLAIN QUERY PLAN`. |
| `SHS-FK-001` | Consider | No index on the child table starts with the foreign key's columns (in any order), and they are not the rowid alias. Deleting or re-keying a parent row then scans the child table. | Only matters with enforcement on and parent deletes or updates, or queries by those columns. |
| `SHS-FK-002` | Consider | A foreign key names a parent table that does not exist. | The parent may be created later or live in an attached database. |
| `SHS-TBL-001` | Info | A rowid table has no declared primary key; its rowids can change on `VACUUM`. | Normal for logs and staging tables nothing references by rowid. |
| `SHS-TBL-002` | Info | A table with at least 10,000 counted rows has no index. | Fine if it is only scanned, appended to or looked up by rowid. |
| `SHS-PLAN-001` | Info | There are user indexes but no `sqlite_stat1` (ANALYZE has not run). | The planner's defaults work for most schemas. The tool never runs ANALYZE. |
| `SHS-STO-001` | Info | At least 25 % of the pages (and at least 16) are on the freelist. | Free pages are reused. Only `VACUUM` by the owner, with a backup, shrinks the file; the tool never runs it. |

## Limits and cancellation

| Option | Default | CLI |
|---|---|---|
| Integrity check mode | full | `--quick`, `--no-integrity` |
| Integrity messages | 100 | `--max-errors N` |
| Integrity time limit | 120 s | `--time-limit S` (all checks) |
| Row counts / time budget | on / 30 s | `--no-row-counts` |
| Foreign key rows per table / time limit | 10,000 / 60 s | |
| Size breakdown / time limit | on / 60 s | `--no-size-breakdown` |
| Busy timeout | 2 s | `--busy-timeout S` |
| Consistent snapshot | on | `--no-snapshot` |
| Immutable | off | `--immutable` |

Cancellation (the Cancel button, Ctrl+C in the CLI, or a `CancellationToken` in the API)
interrupts the running SQLite statement and returns a partial report marked as cancelled.
