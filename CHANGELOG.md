# Changelog

All notable changes are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow
[Semantic Versioning](https://semver.org/). The JSON report has its own `schema_version`; see
[docs/output-formats.md](docs/output-formats.md).

## [Unreleased]

### Added

- Read-only inspection engine (`SqliteHealthStudio.Core`, no UI dependencies): opens databases with
  `mode=ro`, `query_only`, extension loading disabled, checkpoint-on-close disabled, defensive mode,
  an authorizer and a statement allowlist; never runs VACUUM, REINDEX, ANALYZE, checkpoints,
  migrations or repairs.
- Checks: `integrity_check(N)` or `quick_check(N)`; tables, indexes, views and triggers with row
  counts; `foreign_key_check` with violation counts and broken definitions; page, freelist and header
  statistics; size by table and index through `dbstat` when the SQLite build has it (reported as
  "not supported" otherwise, which is the case for the bundled SQLite).
- Explainable observations with rule ids, evidence and caveats: duplicate and prefix-redundant
  indexes, foreign keys without a supporting index, missing parent tables, tables without a primary
  key, large tables without indexes, missing planner statistics, high freelist ratio.
- Notes on WAL mode, side files, hot journals, snapshot consistency and foreign key enforcement.
- Time limits, row limits, schema object limit, busy timeout and cancellation for every expensive
  step; partial results are labelled.
- HTML (self-contained, escaped, no scripts), JSON (schema 1.0, `schemas/report-v1.schema.json`,
  deterministic option) and text output; no row values, full path only on request.
- Avalonia 12 desktop app (Windows, macOS, Linux) with summary, integrity, tables and indexes,
  foreign keys, pages and size, and observations views, options, cancellation and export.
- `sqlite-health` command-line entry point with exit codes for CI.
- Synthetic demo database with committed example reports, real headless screenshots, test fixtures
  generated at run time (healthy, empty, malformed, truncated, locked, WAL, large), and CI on Linux,
  Windows and macOS.

[Unreleased]: https://github.com/jahau/sqlite-health-studio/commits/main
