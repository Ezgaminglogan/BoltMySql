![BoltMySql — Fast, Zero-Ceremony, Anti-SQL-Injection MySQL & MariaDB Micro-ORM for .NET](https://raw.githubusercontent.com/Ezgaminglogan/BoltMySql/main/docs/assets/banner.jpg)

[![CI](https://github.com/Ezgaminglogan/BoltMySql/actions/workflows/ci.yml/badge.svg)](https://github.com/Ezgaminglogan/BoltMySql/actions/workflows/ci.yml)
[![NuGet](https://img.shields.io/nuget/v/BoltMySql.svg)](https://www.nuget.org/packages/BoltMySql)
![.NET Targets](https://img.shields.io/badge/.NET-netstandard2.0%20%7C%20net8.0+-512BD4)
![MySqlConnector](https://img.shields.io/badge/Driver-MySqlConnector-00758F)
[![MIT License](https://img.shields.io/badge/License-MIT-green.svg)](https://github.com/Ezgaminglogan/BoltMySql/blob/main/LICENSE)

# BoltMySql

A fast, zero-ceremony, anti-SQL-injection MySQL & MariaDB micro-ORM for **all .NET versions** (`.NET Framework 4.6.2–4.8.1` and `.NET 6/8/9/10` — WinForms, WPF, Blazor, Web API, and Console apps).

## Why BoltMySql?

- **1-line setup** — `var db = new BoltDb(connectionString);` — no `DbContext`, no `OnModelCreating`, no `ServerVersion.AutoDetect`.
- **Zero raw SQL for daily work** — clean async functions for CRUD, paging, aggregates, partial updates (`PatchAsync`), and transactions.
- **Anti-SQL-injection by design** — identifiers come strictly from compiled C# metadata validated against `^[A-Za-z_][A-Za-z0-9_]*$`; every value is bound as `@p0`, `@p1`; `LIKE` wildcards are escaped; unsupported lambda nodes fail closed with `NotSupportedException`.
- **Fast** — within 8% of hand-written MySqlConnector code, close to Dapper, and faster than EF Core + Pomelo on every measured workload ([benchmarks below](#performance)).
- **Additive-only auto-tables** — `EnsureTableAsync<T>()` creates missing tables, columns, and indexes without ever dropping data.
- **MariaDB 10.4+ & MySQL 8.x safe** — `utf8mb4` by default, `LAST_INSERT_ID()`, and no aliased single-table `DELETE`.

---

## Performance

Time relative to hand-written MySqlConnector code (**1.00 = raw speed, lower is better**). Same queries, same data, same MariaDB 10.11 server for every library:

| Workload | Dapper | EF Core + Pomelo | **BoltMySql** |
|---|---|---|---|
| Find one row by id | 1.04 | 1.32 | **1.04** |
| List of 100 rows | 1.01 | 1.19 | **1.05** |
| Insert one row | 1.00 | 1.18 | **0.99** |
| Join of 200 rows into a DTO | 1.02 | 1.18 | **1.08** |

Memory allocated per call: BoltMySql uses 1.13–1.31× the raw baseline, against 1.92–2.99× for EF Core + Pomelo.

<sub>BenchmarkDotNet 0.15.8, .NET 10, GitHub Actions `ubuntu-latest` (AMD EPYC 7763), Dapper 2.1.100, Pomelo 9.0.0 with `AsNoTracking` and a pooled context factory. Measured with v0.2.1 (typed row reads and cached projections). Absolute times depend on the machine and network, so compare the ratios. Code: [`benchmarks/BoltMySql.Benchmarks`](https://github.com/Ezgaminglogan/BoltMySql/tree/main/benchmarks/BoltMySql.Benchmarks). Rerun it yourself with **Actions → Benchmarks → Run workflow** ([how to run locally](https://github.com/Ezgaminglogan/BoltMySql/blob/main/docs/raw-sql-to-boltmysql.md#measure-it-yourself)).</sub>

---

## Installation

```bash
dotnet add package BoltMySql
```

Or via Package Manager Console (`.NET Framework 4.6.2–4.8.1` & `.NET 6/8/9/10`):

```powershell
Install-Package BoltMySql
```

---

## Quick Start

### 1. Define a Plain POCO (No Base Class Required)

```csharp
using BoltMySql;

[Table("clients")]
public class Client
{
    [Key, AutoIncrement]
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

### 2. Run CRUD, Queries, Patches & Transactions

```csharp
using BoltMySql;

var db = new BoltDb("Server=localhost;Database=myapp;User=root;Password=;");

// Additive-only schema sync (safe to run at startup)
await db.EnsureTableAsync<Client>();

// Create
var id = await db.InsertAsync(new Client { FullName = "Juan Dela Cruz", CenterId = 7 });
await db.InsertManyAsync(newClients);

// Read & Fluent Query
var client = await db.FindAsync<Client>(id);
var active = await db.From<Client>()
    .Where(x => x.CenterId == 7 && x.IsActive)
    .OrderBy(x => x.FullName)
    .Page(1, 50)
    .ToListAsync();

// Paging & Aggregates
var page = await db.GetPageAsync<Client>(page: 1, pageSize: 25, where: x => x.IsActive);
var count = await db.CountAsync<Client>(x => x.CenterId == 7);
var total = await db.SumAsync<Client>(x => x.Balance, x => x.IsActive);

// Partial update without loading the full row
await db.PatchAsync<Client>(
    where: x => x.Id == id,
    set: s => s.Set(x => x.Balance, 2500m));

// Atomic multi-statement transaction
await db.TransactionAsync(async tx =>
{
    await tx.InsertAsync(payment);
    await tx.UpdateAsync(loan);
});

// Delete
await db.DeleteAsync<Client>(id);
await db.DeleteWhereAsync<Client>(x => !x.IsActive);
```

### 3. Works Everywhere (.NET Framework & .NET 8/10)

```csharp
// WinForms / WPF / Console — keep one thread-safe instance
public static readonly BoltDb Db = new BoltDb(connectionString);

// ASP.NET Core / Blazor DI — register as Singleton (stateless & thread-safe)
builder.Services.AddSingleton(new BoltDb(
    builder.Configuration.GetConnectionString("Default")!));
```

---

## Supported Attributes

| Attribute | Effect |
|---|---|
| `[Table("name")]` | Custom table name (defaults to class name) |
| `[Column("name")]` | Custom column name (defaults to property name) |
| `[Key]` | Primary key (required for `FindAsync`, `UpdateAsync`, `DeleteAsync`) |
| `[AutoIncrement]` | Marks `int`/`long`/`short` key as `AUTO_INCREMENT` and populates it via `LAST_INSERT_ID()` |
| `[Required]` | `NOT NULL` |
| `[MaxLength(n)]` | `VARCHAR(n)` (strings default to `VARCHAR(255)`) |
| `[Text]` / `[Text(Long = true)]` | `TEXT` / `LONGTEXT` |
| `[Precision(p, s)]` | `DECIMAL(p,s)` (defaults to `DECIMAL(18,2)`) |
| `[Index(name?)]` | Non-unique index |
| `[UniqueIndex(name?)]` | Unique index |
| `[Ignore]` | Excluded from schema and SQL mapping |

---

## Project Structure

```text
BoltMySql/
├── BoltMySql.slnx
├── src/BoltMySql/                 # netstandard2.0;net8.0 core library (MySqlConnector only)
│   ├── Mapping/                   # EntityMap, TypeMap, expression-compiled CompiledMapper
│   └── Sql/                       # SqlDialect, WhereTranslator, SqlBuilder, SchemaBuilder
├── tests/BoltMySql.Tests/
│   ├── Unit/                      # Zero-DB unit, schema, SQL generation & SQL-injection tests
│   └── Integration/               # Opt-in live MariaDB/MySQL tests (gated on BOLTMYSQL_TEST_DB)
└── docs/                          # Developer guides & repository artwork
```

---

## Building & Testing

```powershell
# Build (targets netstandard2.0 + net8.0) and run zero-DB unit & security tests
dotnet build BoltMySql.slnx
dotnet test BoltMySql.slnx --no-build
```

To also run the live MariaDB/MySQL integration tests against an isolated temporary database (`boltmysql_test_*`, auto-created and dropped):

```powershell
$env:BOLTMYSQL_TEST_DB = "Server=localhost;User=root;Password=;"
dotnet test BoltMySql.slnx
```

---

## Documentation & Roadmap

| Guide | What you'll learn |
|---|---|
| [Getting Started](https://github.com/Ezgaminglogan/BoltMySql/blob/main/docs/getting-started.md) | Setup, connection strings, WinForms (.NET Framework) & Blazor/ASP.NET Core DI, `BoltOptions` |
| [Querying, CRUD, Patch & Transactions](https://github.com/Ezgaminglogan/BoltMySql/blob/main/docs/querying-and-crud.md) | Every `IBoltSession` method, fluent `From<T>()`, supported `Where` lambdas, and safe raw SQL |
| [From Raw SQL to BoltMySql](https://github.com/Ezgaminglogan/BoltMySql/blob/main/docs/raw-sql-to-boltmysql.md) | Side-by-side SQL → BoltMySql for CREATE, INSERT, SELECT, JOIN, UPDATE, DELETE, plus speed tips |
| [Schema, Attributes & Type Mapping](https://github.com/Ezgaminglogan/BoltMySql/blob/main/docs/schema-and-types.md) | All attributes, CLR-to-MySQL types, and additive-only `EnsureTableAsync<T>()` |
| [Troubleshooting & FAQ](https://github.com/Ezgaminglogan/BoltMySql/blob/main/docs/troubleshooting.md) | Common errors (`NotSupportedException`, `[Key]`, transactions) and live DB testing |

Project specs & policies:
- [BLUEPRINT.md](https://github.com/Ezgaminglogan/BoltMySql/blob/main/BLUEPRINT.md) — Complete architecture specification & 3-phase roadmap (Phase 1 MVP complete; Phase 2 Roslyn Source Generator; Phase 3 NuGet packaging)
- [AGENTS.md](https://github.com/Ezgaminglogan/BoltMySql/blob/main/AGENTS.md) — Architecture & security invariants
- [SECURITY.md](https://github.com/Ezgaminglogan/BoltMySql/blob/main/SECURITY.md) — Security guarantees & vulnerability reporting
- [CONTRIBUTING.md](https://github.com/Ezgaminglogan/BoltMySql/blob/main/CONTRIBUTING.md) — Contribution guidelines
- [CHANGELOG.md](https://github.com/Ezgaminglogan/BoltMySql/blob/main/CHANGELOG.md) — Release history

## License

[MIT](https://github.com/Ezgaminglogan/BoltMySql/blob/main/LICENSE)
