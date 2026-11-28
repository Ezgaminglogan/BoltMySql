# Troubleshooting & FAQ

## `NotSupportedException` in `Where`, `OrderBy`, or `SumAsync`

**Why it happens:** BoltMySql fails closed whenever a lambda expression uses a method or operator it cannot safely translate into parameterized MySQL SQL (for example `x.FullName.ToLower() == "juan"`, `x.Balance + 10 > 100`, `x.CreatedAtUtc.Year == 2026`, or accessing an `[Ignore]` property).

**How to fix:**
- For case-insensitive text search, MySQL's `utf8mb4_unicode_ci` collation is already case-insensitive — write `x.FullName == "juan"` or `x.FullName.Contains("juan")` directly without `.ToLower()`.
- For date ranges, compare against computed bounds instead of `.Year`/`.Month`:
  ```csharp
  var start = new DateTime(2026, 1, 1);
  var end = new DateTime(2027, 1, 1);
  var rows = await db.GetAsync<Client>(x => x.CreatedAtUtc >= start && x.CreatedAtUtc < end);
  ```
- For complex SQL expressions or multi-table `JOIN`s, use `RawQueryAsync<T>` with named parameters.

---

## `InvalidOperationException: Entity '...' must define a [Key] property`

`FindAsync`, `UpdateAsync`, and `DeleteAsync` require exactly one `[Key]` attribute on the entity class. Add `[Key]` (and `[AutoIncrement]` for auto-increment integer IDs) to your primary key property, or use `FirstOrDefaultAsync` / `PatchAsync` / `DeleteWhereAsync` if your table has no single key.

---

## `ArgumentException: Invalid SQL identifier`

Table, column, and index names (including custom `[Table("...")]`, `[Column("...")]`, `[Index("...")]`, `[UniqueIndex("...")]` values) must match `^[A-Za-z_][A-Za-z0-9_]*$`. Spaces, hyphens, semicolons, quotes, and leading digits are rejected intentionally to guarantee identifier safety.

---

## Why isn't `PatchAsync` / `DeleteWhereAsync` modifying rows inside `TransactionAsync`?

Check that you called `tx.PatchAsync(...)` on the transaction parameter `tx`, **not** `db.PatchAsync(...)` on the outer `BoltDb` instance. Calling `db.*` inside `TransactionAsync` opens a separate connection outside the transaction (and can deadlock if both touch the same rows).

---

## Does BoltMySql work with XAMPP MariaDB 10.4 and MySQL 8.x?

Yes. BoltMySql avoids aliased single-table `DELETE` statements (which MariaDB 10.4 rejects), uses `LAST_INSERT_ID()`, creates `utf8mb4` tables, and runs on `MySqlConnector` without `ServerVersion.AutoDetect`.

---

## Running Live Database Integration Tests Locally

By default, `dotnet test` runs all 35 unit and security tests and skips the 4 live DB tests. To run the full live integration suite against a local MariaDB/MySQL server (e.g., XAMPP):

```powershell
$env:BOLTMYSQL_TEST_DB = "Server=localhost;User=root;Password=;"
dotnet test BoltMySql.slnx
```

The test fixture creates a temporary `boltmysql_test_<guid>` database, runs all integration tests inside it, and drops it automatically afterward.
