# Read-only guarantees, WAL and concurrent access

sqlite-health-studio never modifies the database it inspects. This page lists how that is enforced,
what SQLite itself may still do next to the file, and what "consistent" means when other programs use
the database at the same time.

## Layers

Every inspection opens its own connection (`src/SqliteHealthStudio.Core/Sql/ReadOnlySession.cs`):

1. **Read-only open.** The file is opened through a `file:///…?mode=ro` URI with
   `SQLITE_OPEN_READONLY` (`Mode=ReadOnly`), a private cache and no connection pooling. SQLite then
   opens the file with read-only OS permissions, so writes fail at the operating-system level too.
   The file is never created: a missing path is reported as "does not exist".
2. **No extension loading.** `sqlite3_enable_load_extension(0)` and
   `SQLITE_DBCONFIG_ENABLE_LOAD_EXTENSION=0`; the authorizer also denies `load_extension()`.
3. **Connection hardening.** `SQLITE_DBCONFIG_NO_CKPT_ON_CLOSE=1` (closing never checkpoints a WAL
   into the main file), `SQLITE_DBCONFIG_DEFENSIVE=1`, `SQLITE_DBCONFIG_TRUSTED_SCHEMA=0`, and
   triggers and views disabled on this connection.
4. **`PRAGMA query_only=ON`.** The only statement that sets anything; it changes the connection,
   not the file, and runs before the authorizer is installed.
5. **Authorizer.** `sqlite3_set_authorizer` denies every action except `SELECT`, column reads,
   `BEGIN`/`COMMIT`/`ROLLBACK`, functions other than `load_extension` and a few file functions, and
   these PRAGMAs: `page_size`, `page_count`, `freelist_count`, `journal_mode`, `auto_vacuum`,
   `encoding`, `user_version`, `application_id`, `schema_version`, `compile_options`, `query_only`,
   `table_list` (all without an argument, so no assignment), `integrity_check(N)` and
   `quick_check(N)` (numeric argument only), and `foreign_key_check`, `table_xinfo`, `index_list`,
   `index_xinfo`, `foreign_key_list` (with a name argument).
6. **Statement allowlist.** `Statements.IsAllowed` accepts only the fixed statements in
   `Statements.cs` and three templates whose only variable part is a quoted identifier or a number.

Schema comparison (`SchemaComparer`, `sqlite-health compare-schema`) opens each of the two files
with this same session and the same options (busy timeout, immutable). It reads `sqlite_version()`,
`PRAGMA journal_mode`, `sqlite_schema` and `PRAGMA table_list`, `table_xinfo`, `index_list`,
`index_xinfo` and `foreign_key_list` inside one `BEGIN … ROLLBACK` read transaction per file. The
only statements added for it are two `SELECT … FROM pragma_table_xinfo(@name)` and
`pragma_foreign_key_list(@name)` variants that also return `dflt_value` and `match`; no authorizer
entry was added. View and trigger definitions are read as text from `sqlite_schema`: views are never
queried and triggers are disabled on the connection, so stored SQL never runs. Comparison output is
written only to the path you choose, and never over either database or its side files.

Tests (`tests/SqliteHealthStudio.Tests/ReadOnlyTests.cs`):

- a full inspection of healthy, findings, malformed, foreign-key-mismatch and empty databases
  leaves the file's bytes (SHA-256), length and modification time unchanged and creates no files;
- a WAL database with an active writer and committed frames in the `-wal` file: the main file and
  the `-wal` file are byte-for-byte and timestamp unchanged;
- `VACUUM`, `REINDEX`, `ANALYZE`, PRAGMA assignments, `wal_checkpoint`, `writable_schema`, DML,
  DDL, `ATTACH` and `load_extension` are refused by the allowlist, **and** still refused when the
  allowlist is bypassed (authorizer, `query_only`, read-only open);
- comparing the schemas of the same kinds of databases in both directions leaves both files' bytes
  and modification times unchanged and creates no files, and comparing with a WAL database that has
  an active writer leaves its main file and `-wal` file unchanged (`SchemaComparisonTests.cs`);
- CI additionally inspects a copy of the demo database, and compares the schemas of copies of the
  two demo databases, with file mode `0444`.

## Rollback-journal databases

- A reader takes a shared lock. With the default **consistent snapshot**, the inspection holds one
  read transaction from the first check to the last, so every section describes the same committed
  state. While it runs, **writers in other processes wait** (or get `SQLITE_BUSY` if their busy
  timeout expires). Turn the option off (`--no-snapshot`) to take a lock per statement instead;
  then sections can describe different states if someone writes in between.
- If another process holds a write lock, the inspection waits up to the busy timeout (default 2 s,
  at least 1 s) and then reports the database as **locked**. It never breaks or steals locks.
- A **hot journal** (`-journal` left by a writer that crashed) must be rolled back by a connection
  with write access before the database is consistent. The tool does not do that; it reports
  `SQLITE_READONLY_ROLLBACK` with an explanation. Open the database once with its own application,
  or inspect a copy made with that application's backup procedure.

## WAL databases

- In WAL mode, committed transactions may live only in the `-wal` file until a checkpoint copies
  them into the main file. The inspection reads the main file **and** the `-wal` file, so it sees
  every committed transaction. It never checkpoints. Copying only the main file of a WAL database
  (for example to send it to someone) can silently lose those transactions; copy all three files,
  or use the application's backup procedure.
- **Side files.** A WAL database cannot be read without its shared-memory index (`-shm`). Even a
  read-only connection opens the `-shm` file read/write when it can, updates it (reader marks), and
  may **create** empty `-wal` and `-shm` files if they do not exist. Because checkpoint-on-close is
  disabled, those files are left in place when the inspection ends; they are empty or hold only the
  index, and the next writer reuses or removes them. They are not deleted by this tool, because
  another process may have opened the database in the meantime and be using them. The main file and
  the contents of an existing `-wal` file are never modified.
- **Read-only media or directories.** If SQLite cannot create or write the `-shm` file, opening a
  WAL database fails with `SQLITE_CANTOPEN` or one of the `SQLITE_READONLY_*` codes, unless the
  `-shm` and `-wal` files already exist (SQLite 3.22 and later can then read them without write
  access). The error message explains the options: copy the database together with its `-wal` and
  `-shm` files to a writable location, or open it as **immutable**.
- **Immutable** (`--immutable`, the `Immutable` option) opens with `immutable=1`: SQLite takes no
  locks and ignores the `-wal` and `-shm` files. That is only correct for files nothing can change,
  such as a database on a read-only disk image or a copy. Transactions still in a `-wal` file are
  not seen. Reports carry a warning when this option was used.
- **Concurrency.** WAL readers do not block writers. With the consistent snapshot, the inspection
  reads one snapshot; transactions committed after it started are not included, and checkpoints by
  other connections cannot move past the snapshot until the inspection ends (the `-wal` file may grow
  meanwhile).

## Other effects outside the database

- The operating system may update the file's **access time** (atime) when it is read; the
  modification time is not changed.
- Exported reports are written only to paths you choose, and never over the database or its
  `-wal`, `-shm` or `-journal` files.
