# AGENTS.md — BoltMySql

> **Immediate AI instructions:** When asked to build, continue, or work on this repository, read [BLUEPRINT.md](BLUEPRINT.md) first and execute the next incomplete phase in order without asking unnecessary clarifying questions. Only pause to ask if a hard blocker occurs (missing SDK, unreachable test DB, or conflicting requirement).

## Project Identity

- **Name:** `BoltMySql`
- **Mission:** A dead-simple, zero-ceremony, high-speed MySQL/MariaDB micro-ORM for **all .NET types** (`.NET Framework 4.6.2–4.8.1` and `.NET 6/8/9/10` — WinForms, WPF, Blazor, Web API, Console).
- **Philosophy:** Zero `DbContext`, zero `ServerVersion.AutoDetect`, zero change-tracking traps, zero raw SQL required for everyday CRUD/queries, and **anti-SQL-injection by construction**.

## Non-Negotiable Architecture Rules

1. **Multi-target compatibility:**
   - Core library (`src/BoltMySql/BoltMySql.csproj`) targets `netstandard2.0;net8.0` (C# `latest` with `<LangVersion>latest</LangVersion>` and polyfills only if needed — keep `netstandard2.0` clean).
   - Source generator (`src/BoltMySql.Generator/BoltMySql.Generator.csproj`, Phase 2) MUST target `netstandard2.0` (`IIncrementalGenerator`) so Roslyn loads it in every SDK/IDE.
   - **Single runtime dependency:** `MySqlConnector` only. Never depend on EF Core, Pomelo, or Oracle `MySql.Data`.
2. **Anti-SQL-Injection (Security Invariants — NEVER violate):**
   - Table and column names come **exclusively** from compiled C# types/properties or `[Table]`/`[Column]` attributes, validated against `^[A-Za-z_][A-Za-z0-9_]*$` and wrapped in MySQL backticks (`` `Name` ``).
   - Every runtime value (`Where`, `Insert`, `Update`, `Patch`, `IN`, `LIKE`) MUST be bound as a `MySqlParameter` (`@p0`, `@p1`, …). Never interpolate values into SQL strings.
   - `StartsWith`, `Contains`, and `EndsWith` MUST escape `\`, `%`, and `_` in the parameter value and emit `ESCAPE '\\'` (MySQL default) or explicit `ESCAPE '!'` so user input like `100%` or `' OR 1=1--` can never alter query semantics.
   - Unsupported expression nodes MUST throw `NotSupportedException` (fail closed — never fall back to client-side full-table evaluation!).
   - An explicit parameterized escape hatch (`RawQueryAsync` / `RawExecuteAsync`) may exist ONLY with `FormattableString` or `(string sql, object? parameters)` — never unparameterized string concatenation helpers.
3. **MariaDB 10.4+ AND MySQL 8.x Compatibility:**
   - Never emit `DELETE FROM \`Table\` AS alias` (MariaDB 10.4 rejects table aliases in simple `DELETE`).
   - Use `LAST_INSERT_ID()` after `INSERT` for auto-increment integer keys; use client-generated or supplied `Guid` (`CHAR(36)`) for Guid keys.
   - Always use `utf8mb4` (`CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci`) when creating tables.
4. **Schema Safety (`EnsureTableAsync<T>()`):**
   - Strictly **additive-only**: `CREATE TABLE IF NOT EXISTS`, add missing columns (`ALTER TABLE ADD COLUMN`), add missing indexes (`CREATE INDEX`).
   - **NEVER** auto-drop tables, drop columns, or shrink column lengths — a property rename must never destroy live data.
5. **Zero-Ceremony Concurrency & Performance:**
   - `BoltDb` is stateless and thread-safe (holds only connection string + compiled/cached type metadata). Register as a singleton or `new BoltDb(cs)` directly.
   - Every top-level call opens a pooled `MySqlConnection` and disposes it immediately — no "second operation on same DbContext" errors.
   - Multi-statement atomic writes go through `await db.TransactionAsync(async tx => { ... })`, where `tx` owns the single open connection + `MySqlTransaction`.
   - Never use runtime `PropertyInfo.GetValue` / `SetValue` in hot row-mapping loops: use compiled `Expression` delegates in Phase 1 and Roslyn `IIncrementalGenerator` in Phase 2.
6. **Ponytail Ultra Simplicity:**
   - Smallest clean implementation that satisfies every rule in `BLUEPRINT.md`.
   - No DI container requirements, no XML config files, no bloated base classes (`EntityBase` not required — plain POCOs only!).

## Testing & Verification Rules

- **Unit tests** (SQL generation, parameter binding, SQL-injection attack vectors, `LIKE` wildcard escaping, type mapping, unsupported-expression fail-closed) must run with zero external database via `dotnet test`.
- **Integration tests** run ONLY against an **isolated** test MySQL/MariaDB server pointed to by `BOLTMYSQL_TEST_DB` (creates & drops its own `boltmysql_test_*` database; skips cleanly when unset). Never touch a user's live/dev database!
- Before claiming any phase complete, run `dotnet build` (0 warnings, 0 errors) and `dotnet test` and report exact pass/fail counts.
