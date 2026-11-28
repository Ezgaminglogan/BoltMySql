# Changelog

All notable changes to **BoltMySql** are documented in this file.

## [0.1.1] - 2026-11-28

### Fixed
- Replaced raw HTML banner/badge tags and relative links in `README.md` with pure Markdown and absolute GitHub URLs so the package README, banner image, badges, and doc links render cleanly on NuGet.org.

## [0.1.0] - 2026-11-28

### Added — Phase 1 (MVP)
- Multi-targeted core library (`netstandard2.0;net8.0`) depending solely on `MySqlConnector`.
- POCO attributes (`[Table]`, `[Column]`, `[Key]`, `[AutoIncrement]`, `[Required]`, `[MaxLength]`, `[Text]`, `[Precision]`, `[Index]`, `[UniqueIndex]`, `[Ignore]`).
- `EntityMap` with strict identifier validation (`^[A-Za-z_][A-Za-z0-9_]*$`) and cached metadata.
- `CompiledMapper<T>` using compiled `System.Linq.Expressions` delegates for zero-reflection hot-loop row reading and property access.
- `WhereTranslator` with fail-closed `NotSupportedException`, `IS NULL` / `IS NOT NULL`, enum handling, `LIKE ... ESCAPE '!'` wildcard escaping, and `IN` clauses (including empty-collection `1 = 0` safety).
- `SchemaBuilder` and additive-only `EnsureTableAsync<T>` (`CREATE TABLE IF NOT EXISTS`, missing column & index additions, never destructive).
- `BoltDb`, `IBoltSession`, `BoltSession`, `BoltQuery<T>` (`From<T>()`), `PatchBuilder<T>`, `PagedResult<T>`, `BoltOptions`, and `TransactionAsync`.
- Unit, SQL-injection security, schema DDL, and gated MariaDB/MySQL integration test suites (35 unit tests + 4 live DB integration tests).
