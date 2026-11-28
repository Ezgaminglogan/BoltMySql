# Micro-ORM completion — design (approved 2026-11-28)

## Intent
Make everyday queries friendly without raw SQL, keeping AGENTS.md invariants: no change tracking, every value parameterized, identifiers only from C# metadata, unsupported expressions throw.

## Goals (build now)
- Aggregates on the fluent query: `MinAsync`, `MaxAsync`, `AvgAsync`, `SumAsync` for any numeric column.
- Multi-column ordering: `ThenBy` / `ThenByDesc`.
- Date parts in `Where`: `x.Date.Year`, `.Month`, `.Day` → `YEAR(col)`, `MONTH(col)`, `DAY(col)`.
- `UpsertAsync<T>` on `IBoltSession` via `INSERT ... ON DUPLICATE KEY UPDATE` (MySQL 8 + MariaDB 10.4 safe, uses `VALUES(col)` form).
- Projection: `.Select(x => new Dto { A = x.A })` / `new Dto(x.A, ...)` selects only those columns.
- Two-table inner join: `db.From<A>().Join<B>((a, b) => a.BId == b.Id)` with `.Where((a, b) => ...)`, `.OrderBy`, `.Page`, `.Select((a, b) => new Row { ... })`.

## Non-goals (deferred)
Source generator, `[RowVersion]`, `Include`, `InsertManyAsync` id back-fill, outer joins, GROUP BY.

## Anti-goals
Any client-side evaluation fallback; any string-built SQL from user input; growing `IBoltSession` beyond `UpsertAsync`.

## Approaches
- A. Fluent only — consistent, but Upsert is a write and belongs beside Insert.
- B. Flat `IBoltSession` methods — interface grows to ~25 members, breaks implementers.
- **C. Mix (picked):** reads on `BoltQuery<T>`, `UpsertAsync` on `IBoltSession`.

## How
- New internal interface `ISqlRunner` (implemented by `BoltDb` and `BoltSession`) with `QueryAsync<T>`, `QueryRowsAsync` and `ScalarAsync` over a `SqlFragment`. `BoltQuery` uses it when the session supports it; else throws `NotSupportedException`.
- Join columns are qualified with table names (`` `loans`.`Id` ``) — no aliases, so the DELETE rule is untouched.
- `WhereTranslator` gains multi-parameter support (lambda param → `EntityMap`) and a `qualify` flag; single-table SQL output stays byte-identical.
- Projection mapping: read each projected column into its target member by ordinal using the existing `DataReaderHelpers` (compiled once per query shape is a later optimization — shortcut noted in code).

## Addendum — relationships (approved 2026-11-28, approach A)
- `[ForeignKey(typeof(Customer))]` on a child column. Convention fallback for loading only: `{NavName}Id` or `{Principal}Id`.
- Navigation properties (entity-typed or `List<T>`/`ICollection<T>`/`IEnumerable<T>`… of entities) are skipped by the column mapper.
- `db.From<Customer>().Include(c => c.Orders)` (one-to-many) and `db.From<Order>().Include(o => o.Customer)` (many-to-one): one extra `WHERE key IN (@p…)` query per Include, run after the main query. No lazy loading, no tracking, no nested ThenInclude yet.
- `EnsureTableAsync` adds missing `FOREIGN KEY` constraints (`FK_{table}_{column}`, default RESTRICT — never CASCADE, never drops). Only explicit `[ForeignKey]` columns get constraints. Principal table must exist first; column type must equal the principal key type — both fail with a clear message.
- Rejected: B (lookup helper — manual wiring), C (joins only — no object graphs).

## Left to the builder
Exact error messages, test names, internal helper layout.
