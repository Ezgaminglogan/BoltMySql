# Changelog

All notable changes to **BoltMySql** are documented in this file.

## [0.2.2] - 2026-12-09

### Changed
- Inserts and upserts with `[AutoIncrement]` keys read the new id from the server's OK packet (`MySqlCommand.LastInsertedId`) instead of sending a second `SELECT LAST_INSERT_ID()` statement.
- `FindAsync`, `FirstOrDefaultAsync` and `GetAsync` use the known column order of their own SELECT instead of matching columns by name on every query (`RawQueryAsync` still matches by name).
- Row mapping checks column types once per result set and then calls typed getters directly, instead of checking the type of every cell. Results whose types differ (e.g. `SUM()` into an `int` property) still use the converting reader.
- Less memory per call: FindById 10.2 → 8.3 KB, Insert 8.3 → 7.3 KB, List100 34.8 → 32.9 KB (BenchmarkDotNet, MariaDB 10.11).

## [0.2.1] - 2026-11-29

### Changed
- README: measured performance table (BoltMySql vs Dapper vs EF Core + Pomelo vs raw MySqlConnector).
- Faster row reading: entity and projection mapping now uses typed getters (`GetInt64`, `GetString`, `GetDecimal`, ...) when the column type matches, instead of boxing every value through `GetValue` + `Convert`. Mismatched types (e.g. `SUM()` results) still convert as before.
- `Select` / join projections reuse their compiled row reader for the same projection shape instead of compiling one per call (~1 ms saved per query; joins were 2.4× slower than raw SQL). Projections that capture variables are still compiled per call so they never return stale values.

### Added
- `benchmarks/BoltMySql.Benchmarks`: BenchmarkDotNet comparison of raw MySqlConnector, Dapper, EF Core + Pomelo and BoltMySql, plus a manual **Benchmarks** GitHub Actions workflow on MariaDB 10.11.

## [0.2.0] - 2026-11-28

> **Breaking:** custom `IBoltSession` implementations must add `UpsertAsync<T>`. `x.Col != value` on nullable columns now matches NULL rows, paging without `orderBy` now sorts by the key, and `long`-backed enums map to `BIGINT`.

### Added
- Fluent `From<T>()`: `ThenBy` / `ThenByDesc`, `MinAsync`, `MaxAsync`, `SumAsync<TResult>`, `AvgAsync` on any column.
- `Select(x => new { ... })` projections that read only the referenced columns (anonymous types, DTOs, constructors).
- Two-table `INNER JOIN`: `From<A>().Join<B>((a, b) => ...)` with `Where`, ordering, paging, `CountAsync`, and `Select`.
- `x.Date.Year` / `.Month` / `.Day` in `Where`, ordering, aggregates and projections (`YEAR()/MONTH()/DAY()`).
- `[ForeignKey(typeof(Parent))]`: `EnsureTableAsync` adds missing `FOREIGN KEY` constraints (RESTRICT, never dropped), checks the parent table exists and the column type matches.
- `From<T>().Include(x => x.Children)` / `.Include(x => x.Parent)`: loads related rows with one `IN (...)` query per Include. Navigation properties are no longer treated as columns.
- Docs: [From Raw SQL to BoltMySql](docs/raw-sql-to-boltmysql.md) guide.
- `IBoltSession.UpsertAsync<T>` (`INSERT ... ON DUPLICATE KEY UPDATE`), returning the row id for `[AutoIncrement]` keys. **Custom `IBoltSession` implementations must add this member.**

### Fixed
- `long`/`uint`-backed enums no longer overflow: values bind as the enum's underlying type, read back as 64-bit, and map to `BIGINT` columns.
- `x.Col != value` on a nullable column now also matches `NULL` rows (`(col <> @p OR col IS NULL)`), matching C# semantics.
- Table, column and index names longer than 64 characters are rejected at map time instead of failing on the server.
- Paging without `orderBy` now orders by the primary key so pages are stable.
- `PatchBuilder.Set` rejects any `[Key]` column (previously only `[AutoIncrement]`).

### Changed
- Docs: clarified `InsertAsync` return value for non-auto-increment keys and that `InsertManyAsync` is not atomic.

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
