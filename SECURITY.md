# Security Policy

## Built-In SQL-Injection Protections

BoltMySql is designed to prevent SQL injection by construction:

- **Validated identifiers only:** Table, column, and index names are derived solely from compiled C# types/attributes, validated against `^[A-Za-z_][A-Za-z0-9_]*$`, and wrapped in MySQL backticks.
- **100% parameterized values:** Every runtime value (`Where`, `Insert`, `InsertMany`, `Update`, `Patch`, `IN`, `LIKE`, `LIMIT`, `OFFSET`) is bound as a `MySqlParameter` (`@p0`, `@p1`, …).
- **Safe `LIKE` escaping:** `StartsWith`, `EndsWith`, and `Contains` escape `!`, `\`, `%`, and `_` and emit `ESCAPE '!'`.
- **Fail-closed expression translation:** Unsupported lambda nodes throw `NotSupportedException` instead of silently falling back or emitting raw fragments.
- **Safe logging:** Optional `BoltOptions.Logger` logs SQL text and execution timing only — never parameter values.

> Note: When using the `RawQueryAsync` / `RawExecuteAsync` escape hatches, always pass dynamic values via the `parameters` argument rather than string interpolation.

## Reporting a Vulnerability

If you discover a security vulnerability (especially an SQL-injection bypass or unsafe DDL generation), please **do not** open a public issue.

Instead, report it privately via GitHub Security Advisories at:
https://github.com/Ezgaminglogan/BoltMySql/security/advisories/new
