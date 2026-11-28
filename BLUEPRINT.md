# BoltMySql — Complete Architecture & Build Blueprint

> Self-contained specification for building **BoltMySql**, a fast, anti-SQL-injection, zero-ceremony MySQL/MariaDB micro-ORM for `.NET Framework 4.6.2–4.8.1` and `.NET 6/8/9/10`.

---

## 1. Goals & Design Principles

| Goal | What it means in practice |
|---|---|
| **1-line setup** | `var db = new BoltDb(connectionString);` — no `DbContext`, no `OnModelCreating`, no `ServerVersion.AutoDetect`. |
| **Simple function-based CRUD** | `EnsureTableAsync`, `InsertAsync`, `FindAsync`, `GetAsync`, `FirstOrDefaultAsync`, `CountAsync`, `SumAsync`, `UpdateAsync`, `PatchAsync`, `DeleteAsync`, `TransactionAsync`. |
| **No raw SQL needed** | Typed C# lambda expressions for `Where`, `OrderBy`, `Patch`, `Count`, `Sum`. |
| **Anti-SQL-injection** | 100% parameterized (`@p0`, `@p1`); identifiers validated and backtick-quoted from C# metadata only. |
| **Fast as raw ADO.NET** | Zero change tracker, zero entity snapshots, compiled delegates (Phase 1) → compile-time Source Generator (Phase 2). |
| **Runs on every .NET** | `netstandard2.0` + `net8.0` via `MySqlConnector` — works in WinForms/WPF (.NET Framework 4.x) and Blazor/Web API/MAUI (.NET 8/10). |
| **MariaDB + MySQL safe** | Tested against MariaDB 10.4+ (XAMPP) and MySQL 8.x without dialect crashes. |

---

## 2. Target Public API (Keep Exactly This Clean)

### Model Definition (Plain POCO — No Base Class Required)
```csharp
using BoltMySql;

[Table("clients")] // optional — defaults to class name
public class Client
{
    [Key, AutoIncrement]               // or [Key] on Guid / string
    public long Id { get; set; }

    [Required, MaxLength(120), Index]
    public string FullName { get; set; } = "";

    [MaxLength(20), UniqueIndex]
    public string? Phone { get; set; }

    [Precision(18, 2)]
    public decimal Balance { get; set; }

    public int CenterId { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    [Ignore]
    public string DisplayLabel => $"{FullName} ({Phone})";
}
```

### Supported Attributes (Minimal Set — Do Not Bloat)
- `[Table("name")]` — custom table name (defaults to type name)
- `[Column("name")]` — custom column name (defaults to property name)
- `[Key]` — primary key (required for `FindAsync`, `UpdateAsync`, `DeleteAsync`)
- `[AutoIncrement]` — marks integer key as `AUTO_INCREMENT`; `InsertAsync` populates it back from `LAST_INSERT_ID()`
- `[Required]` — `NOT NULL`
- `[MaxLength(int)]` — `VARCHAR(n)` (strings without it default to `VARCHAR(255)`; use `[Text]` for `TEXT` / `LONGTEXT`)
- `[Text(Long = false)]` — `TEXT` (or `LONGTEXT` when `Long = true`)
- `[Precision(int precision, int scale)]` — `DECIMAL(p, s)` (default `DECIMAL(18, 2)`)
- `[Index(string? name = null)]` — non-unique index
- `[UniqueIndex(string? name = null)]` — unique index
- `[Ignore]` — excluded from schema and SQL mapping

### Core `BoltDb` & `BoltTx` Methods (Shared Interface `IBoltSession`)
```csharp
public interface IBoltSession
{
    // Schema (additive-only: creates missing table, adds missing columns/indexes, never drops)
    Task EnsureTableAsync<T>(CancellationToken ct = default);

    // Create
    Task<long> InsertAsync<T>(T entity, CancellationToken ct = default);
    Task<int> InsertManyAsync<T>(IEnumerable<T> entities, CancellationToken ct = default);

    // Read
    Task<T?> FindAsync<T>(object id, CancellationToken ct = default);
    Task<T?> FirstOrDefaultAsync<T>(Expression<Func<T, bool>> where, CancellationToken ct = default);
    Task<List<T>> GetAsync<T>(
        Expression<Func<T, bool>>? where = null,
        Expression<Func<T, object>>? orderBy = null,
        bool descending = false,
        int? page = null,
        int? pageSize = null,
        CancellationToken ct = default);
    Task<PagedResult<T>> GetPageAsync<T>(
        int page,
        int pageSize,
        Expression<Func<T, bool>>? where = null,
        Expression<Func<T, object>>? orderBy = null,
        bool descending = false,
        CancellationToken ct = default);

    // Aggregates
    Task<long> CountAsync<T>(Expression<Func<T, bool>>? where = null, CancellationToken ct = default);
    Task<bool> ExistsAsync<T>(Expression<Func<T, bool>> where, CancellationToken ct = default);
    Task<decimal> SumAsync<T>(Expression<Func<T, decimal>> selector, Expression<Func<T, bool>>? where = null, CancellationToken ct = default);

    // Update
    Task<int> UpdateAsync<T>(T entity, CancellationToken ct = default);
    Task<int> PatchAsync<T>(
        Expression<Func<T, bool>> where,
        Action<PatchBuilder<T>> set,
        CancellationToken ct = default);

    // Delete
    Task<int> DeleteAsync<T>(object id, CancellationToken ct = default);
    Task<int> DeleteWhereAsync<T>(Expression<Func<T, bool>> where, CancellationToken ct = default);

    // Safe parameterized escape hatch (for rare multi-table reports)
    Task<List<T>> RawQueryAsync<T>(string sql, object? parameters = null, CancellationToken ct = default);
    Task<int> RawExecuteAsync(string sql, object? parameters = null, CancellationToken ct = default);
}
```

And on `BoltDb` (implements `IBoltSession`):
```csharp
public sealed class BoltDb : IBoltSession
{
    public BoltDb(string connectionString, BoltOptions? options = null);

    public Task TransactionAsync(Func<IBoltSession, Task> work, CancellationToken ct = default);
    public Task<TResult> TransactionAsync<TResult>(Func<IBoltSession, Task<TResult>> work, CancellationToken ct = default);
}
```

Plus a tiny optional **fluent query builder** (`db.From<T>()`) that wraps the exact same SQL engine:
```csharp
var loans = await db.From<Loan>()
    .Where(x => x.CenterId == centerId && x.Status == LoanStatus.Active)
    .OrderByDesc(x => x.StartDate)
    .Page(1, 50)
    .ToListAsync();
```

### Usage Example (`PatchAsync` — Partial Update Without Loading Full Row)
```csharp
await db.PatchAsync<Loan>(
    where: x => x.Id == loanId && x.Status == LoanStatus.Active,
    set: s => s
        .Set(x => x.Status, LoanStatus.PaidOff)
        .Set(x => x.PaidOffAtUtc, DateTime.UtcNow));
```

---

## 3. Solution Layout

```text
BoltMySql/
├── AGENTS.md
├── BLUEPRINT.md
├── README.md
├── BoltMySql.slnx
├── src/
│   ├── BoltMySql/                      # netstandard2.0;net8.0 — Core library + MySqlConnector
│   │   ├── Attributes.cs               # [Table], [Column], [Key], [AutoIncrement], etc.
│   │   ├── BoltOptions.cs              # CommandTimeout, SlowQueryThresholdMs, Logger callback
│   │   ├── BoltDb.cs                   # Public entry point + connection pooling + TransactionAsync
│   │   ├── BoltSession.cs              # Core IBoltSession execution over MySqlConnection/Tx
│   │   ├── BoltQuery.cs                # Optional fluent db.From<T>() builder
│   │   ├── PatchBuilder.cs             # Type-safe partial UPDATE builder
│   │   ├── PagedResult.cs              # record PagedResult<T>(IReadOnlyList<T> Items, long TotalCount, int Page, int PageSize)
│   │   ├── Mapping/
│   │   │   ├── EntityMap.cs            # Cached table/column metadata + identifier validation
│   │   │   ├── CompiledMapper.cs       # Expression-compiled MySqlDataReader -> T + entity -> params
│   │   │   └── TypeMap.cs              # CLR <-> MySQL column type mapping
│   │   └── Sql/
│   │       ├── SqlDialect.cs           # Backtick quoting, LIKE escaping, parameter naming
│   │       ├── WhereTranslator.cs      # Expression<Func<T, bool>> -> parameterized SQL WHERE
│   │       └── SchemaBuilder.cs        # Additive-only CREATE TABLE / ALTER TABLE ADD COLUMN / INDEX
│   └── BoltMySql.Generator/            # Phase 2: netstandard2.0 Roslyn IIncrementalGenerator
└── tests/
    ├── BoltMySql.Tests/                # xUnit on net8.0 (unit + SQL-injection + MariaDB integration)
    └── BoltMySql.NetFxSmoke/           # Optional net48 build/compile smoke test (if .NET Fx targeting pack installed)
```

---

## 4. Expression Translator Grammar (Strict & Predictable)

`WhereTranslator` converts `Expression<Func<T, bool>>` into `(string Sql, List<(string Name, object? Value)> Params)`:

- **Comparisons:** `==`, `!=`, `<`, `<=`, `>`, `>=` (with `== null` → `IS NULL`, `!= null` → `IS NOT NULL`)
- **Boolean logic:** `&&` → `AND`, `||` → `OR`, `!x.IsActive` → `` `IsActive` = 0 ``, `x.IsActive` → `` `IsActive` = 1 ``, parenthesized cleanly
- **String matching:**
  - `x.Name.StartsWith(term)` → `` `Name` LIKE @p0 ESCAPE '!' `` with `EscapeLike(term) + "%"`
  - `x.Name.EndsWith(term)` → `` `Name` LIKE @p0 ESCAPE '!' `` with `"%" + EscapeLike(term)`
  - `x.Name.Contains(term)` → `` `Name` LIKE @p0 ESCAPE '!' `` with `"%" + EscapeLike(term) + "%"`
- **Collection `IN`:**
  - `ids.Contains(x.Id)` (supports `List<T>`, `T[]`, `IEnumerable<T>`, `HashSet<T>`)
  - Empty collection → `1 = 0` (never invalid `IN ()` syntax!)
  - Non-empty → `` `Id` IN (@p0, @p1, ...) ``
- **Closure/captured variable evaluation:** Evaluate right-hand side expressions (local variables, fields, properties, constants, enum values) once into parameter values.
- **Fail closed:** Any unsupported method call or node throws `NotSupportedException` with a clear message telling the caller what isn't supported and pointing to `RawQueryAsync` for complex SQL.

---

## 5. Type Mapping Table (MariaDB 10.4 + MySQL 8.x Safe)

| C# Type | Default MySQL Column | Notes |
|---|---|---|
| `int` | `INT` | `NOT NULL` unless `int?` |
| `long` | `BIGINT` | `AUTO_INCREMENT` when `[AutoIncrement]` |
| `short` / `byte` | `SMALLINT` / `TINYINT UNSIGNED` | |
| `bool` | `TINYINT(1)` | Reads `0`/`1`/`bool` cleanly |
| `decimal` | `DECIMAL(18,2)` | Overridden by `[Precision(p, s)]` |
| `double` / `float` | `DOUBLE` / `FLOAT` | |
| `string` | `VARCHAR(255)` | `[MaxLength(n)]` or `[Text]` / `[Text(Long = true)]` |
| `Guid` | `CHAR(36)` | Stored/parsed as standard 36-char string |
| `DateTime` | `DATETIME(6)` | Preserves microsecond precision |
| `DateTimeOffset` | `DATETIME(6)` | Stored as UTC |
| `DateOnly` (`net8.0+`) | `DATE` | Handled via `#if NET8_0_OR_GREATER` |
| `enum` | `INT` | Cast cleanly to/from underlying integer |
| `byte[]` | `LONGBLOB` | |

---

## 6. Phased Implementation Roadmap (Execute in Order)

### Phase 1 — Core Engine, CRUD, Schema, & Security Tests (MVP)
1. Create `BoltMySql.slnx`, `src/BoltMySql/BoltMySql.csproj` (`netstandard2.0;net8.0`, `MySqlConnector`), and `tests/BoltMySql.Tests/BoltMySql.Tests.csproj` (`net8.0`, xUnit).
2. Implement attributes (`Attributes.cs`), `EntityMap.cs` (strict identifier validation + cached column metadata), and `TypeMap.cs`.
3. Implement `SqlDialect.cs`, `WhereTranslator.cs`, `PatchBuilder.cs`, and `SchemaBuilder.cs` (additive-only `EnsureTableAsync<T>` querying `INFORMATION_SCHEMA.COLUMNS` and `INFORMATION_SCHEMA.STATISTICS` to add only missing columns/indexes).
4. Implement `CompiledMapper.cs` (expression-tree compiled reader & property getters — fast with zero per-row reflection).
5. Implement `BoltDb.cs`, `BoltSession.cs`, `BoltQuery.cs`, `PagedResult.cs`, and `BoltOptions.cs` (including optional slow-query callback).
6. Write comprehensive **unit tests** (zero DB required):
   - SQL-injection attack suite (`' OR 1=1 --`, `; DROP TABLE clients; --`, `100%_test`, invalid attribute names rejected at map time)
   - Every `WhereTranslator` operator, `null` handling, empty `IN` list, nested `AND`/`OR`, fail-closed `NotSupportedException`
   - `SchemaBuilder` DDL generation for every CLR type + additive column/index diffing
   - `InsertManyAsync` batching, `PatchAsync` multi-column updates, `GetPageAsync` SQL
7. Write **MariaDB/MySQL integration tests** (gated on `BOLTMYSQL_TEST_DB`, auto-creating/dropping `boltmysql_test_<guid>`):
   - `EnsureTableAsync` idempotency + adding a new property/column without touching existing rows
   - Full CRUD + `InsertManyAsync` + `GetPageAsync` + `CountAsync` + `SumAsync` + `PatchAsync` + `DeleteWhereAsync`
   - `TransactionAsync` commit and rollback verification
   - Concurrency test (parallel reads/writes across 20 tasks with zero connection/tracking errors)
8. Verify: `dotnet build` (0 warnings, 0 errors) and `dotnet test` (all unit + MariaDB integration tests passing).

### Phase 2 — Compile-Time Source Generator & Performance Polish
1. Add `src/BoltMySql.Generator` (`netstandard2.0`, `IIncrementalGenerator`) triggered by `[BoltEntity]` (or opt-in attribute) to generate zero-reflection `MySqlDataReader → T` mappers and parameter binders at compile time.
2. Auto-register generated mappers via `[ModuleInitializer]` on `net8.0+` (with clean fallback to `CompiledMapper` on `netstandard2.0` / unannotated POCOs).
3. Add simple typed `JoinAsync<T1, T2, TResult>` helper for common 2-table lookups (still 100% parameterized, no raw SQL).
4. Add unit tests verifying generated mapper parity with `CompiledMapper` + BenchmarkDotNet comparison vs raw `MySqlConnector` and EF Core.

### Phase 3 — Multi-Framework Proof & NuGet Packaging
1. Verify `BoltMySql` compiles and runs against `.NET Framework 4.8` (smoke test project if targeting pack is present) and `.NET 8/10`.
2. Add NuGet metadata (`PackageId`, `Description`, `PackageLicenseExpression`, `PackageReadmeFile`, `RepositoryUrl`) and pack cleanly via `dotnet pack -c Release`.
3. Update `README.md` with copy-paste examples for WinForms (.NET Framework 4.8), Blazor (.NET 10), and ASP.NET Core DI registration.
