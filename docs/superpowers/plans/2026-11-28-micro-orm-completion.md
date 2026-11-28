# Micro-ORM Completion Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Friendly fluent reads (aggregates, ThenBy, date parts, Select, 2-table join) plus `UpsertAsync`, without raw SQL.

**Architecture:** One internal `QueryModel` (maps, join-on, wheres, orders, paging) builds every fluent SQL statement; `BoltQuery<T>`, `BoltJoinQuery<T1,T2>` and `BoltSelect<TResult>` are thin builders over it. They execute through internal `ISqlRunner` (implemented by `BoltDb` and `BoltSession`). `WhereTranslator` learns N lambda parameters, table qualification and `YEAR/MONTH/DAY`.

**Tech Stack:** C# latest, netstandard2.0 + net8.0, MySqlConnector, xUnit.

**Spec:** `docs/superpowers/specs/2026-11-28-micro-orm-completion-design.md`

## Global Constraints
- Every value bound as `@pN`; identifiers only from `EntityMap` (backtick-quoted, validated).
- Unsupported nodes throw `NotSupportedException`; no client-side filtering.
- Single-table SQL stays unqualified and byte-identical to today's `SqlBuilder` output.
- `IBoltSession` gains only `Task<long> UpsertAsync<T>(T entity, CancellationToken ct = default)`.
- `dotnet build` 0 warnings / 0 errors; `dotnet test` all green.

## Review Focus
- Self-join (`From<Client>().Join<Client>`) → `NotSupportedException` (qualification by table name would collide).
- `Select(x => x)` or any projection reading the whole entity → `NotSupportedException` at `Select`.
- Aggregate over zero rows (SQL NULL) → `default(TResult)`, never a cast exception.
- `ThenBy` with no prior `OrderBy` → behaves as `OrderBy`.
- Fluent features on a custom `IBoltSession` that is not a runner → old features still delegate; new ones throw `NotSupportedException` with a clear message.

---

### Task 1: Translator, model, runner, aggregates, ThenBy, date parts, Select, Join
**Files:** Modify `Sql/WhereTranslator.cs`, `BoltQuery.cs`, `BoltSession.cs`, `BoltDb.cs`, `Mapping/CompiledMapper.cs`; Create `Sql/QueryModel.cs`, `Sql/ISqlRunner.cs`, `BoltJoinQuery.cs`; Test `tests/.../Unit/FluentQueryTests.cs`, `tests/.../SqlCaptureSession.cs`.

**Interfaces (produces):**
- `internal interface ISqlRunner { Task<List<TRow>> QueryAsync<TRow>(SqlFragment sql, Func<DbDataReader, TRow> map, CancellationToken ct); Task<object?> ScalarAsync(SqlFragment sql, CancellationToken ct); }`
- `BoltQuery<T>`: `ThenBy`, `ThenByDesc`, `MinAsync/MaxAsync/SumAsync<TResult>(Expression<Func<T,TResult>>)`, `Task<decimal> AvgAsync<TResult>(...)`, `BoltSelect<TResult> Select<TResult>(Expression<Func<T,TResult>>)`, `BoltJoinQuery<T,T2> Join<T2>(Expression<Func<T,T2,bool>> on)`.
- `BoltJoinQuery<T1,T2>`: `Where`, `OrderBy/OrderByDesc/ThenBy/ThenByDesc(Expression<Func<T1,T2,object>>)`, `Page`, `CountAsync`, `Select<TResult>(Expression<Func<T1,T2,TResult>>)`.
- `BoltSelect<TResult>`: `ToListAsync`, `FirstOrDefaultAsync`, `ToPageAsync`.

- [ ] Write failing tests (SQL strings per spec examples; DataTable-backed materialization; review-focus cases).
- [ ] Run → fail (compile errors for new API, assertion failure for date parts).
- [ ] Implement; run full suite → green.

### Task 2: UpsertAsync
**Files:** Modify `IBoltSession.cs`, `BoltSession.cs`, `BoltDb.cs`, `Sql/SqlBuilder.cs`, test fake `RecordingSession`; Test `FluentQueryTests.cs`.
- `SqlBuilder.BuildUpsert<T>(T entity, out bool hasAutoIncrementKey)`: all columns (omit auto-inc key when it is 0), `ON DUPLICATE KEY UPDATE col = VALUES(col)`; auto-inc adds `` `Id` = LAST_INSERT_ID(`Id`) `` first and `; SELECT LAST_INSERT_ID();`. No key → `InvalidOperationException`.
- [ ] Failing tests → implement → green.

### Task 3: Docs + changelog + integration test
- [ ] `docs/querying-and-crud.md` section "Fluent queries, joins, projections, upsert"; CHANGELOG Unreleased/Added; integration test exercising Upsert, Join, Select, Max against `BOLTMYSQL_TEST_DB`.
- [ ] `dotnet build` + `dotnet test`, report counts.
