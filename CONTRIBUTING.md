# Contributing to BoltMySql

Thanks for contributing! BoltMySql is built around **simplicity, speed, and zero-compromise SQL-injection safety**.

## Local Development

Requirements: .NET 8+ / .NET 10 SDK.

```powershell
dotnet build BoltMySql.slnx
dotnet test BoltMySql.slnx --no-build
```

### Running Live MariaDB / MySQL Integration Tests

Integration tests are skipped by default so unit tests run with zero external dependencies. To run them against a local test server (never point at a production database — the suite creates and drops an isolated `boltmysql_test_*` database):

```powershell
$env:BOLTMYSQL_TEST_DB = "Server=localhost;User=root;Password=;"
dotnet test BoltMySql.slnx
```

## Non-Negotiable Rules

Read [AGENTS.md](AGENTS.md) and [BLUEPRINT.md](BLUEPRINT.md) before opening a PR:

1. **Multi-target cleanliness:** `src/BoltMySql` must compile cleanly on both `netstandard2.0` and `net8.0` with **0 warnings and 0 errors** and `MySqlConnector` as its only runtime dependency.
2. **Anti-SQL-injection invariants:** Never interpolate user values into SQL strings. All identifiers must come from validated C# metadata (`^[A-Za-z_][A-Za-z0-9_]*$`). Unsupported expression nodes must fail closed (`NotSupportedException`).
3. **MariaDB 10.4+ & MySQL 8.x compatibility:** No aliased single-table `DELETE`, `utf8mb4` tables, and `EnsureTableAsync<T>` must stay strictly additive-only.
4. **Tests required:** Every feature or bug fix needs unit tests (and SQL-injection tests for any SQL generation changes).
