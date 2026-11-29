# From Raw SQL to BoltMySql

You already know the SQL. This page shows the BoltMySql line for each statement you'd write by hand, and how to keep it fast.

Every example uses this model:

```csharp
[Table("clients")]
public class Client
{
    [Key, AutoIncrement] public long Id { get; set; }
    [Required, MaxLength(120), Index] public string FullName { get; set; } = "";
    [MaxLength(20), UniqueIndex] public string? Phone { get; set; }
    [Precision(18, 2)] public decimal Balance { get; set; }
    public int CenterId { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

var db = new BoltDb("Server=localhost;Database=app;User=app;Password=...;");
```

BoltMySql writes the same parameterized SQL you would write by hand (`@p0`, `@p1`, ...). The values are never pasted into the SQL text, so there's nothing to escape.

---

## CREATE TABLE

| Raw SQL | BoltMySql |
|---|---|
| `CREATE TABLE IF NOT EXISTS clients (Id BIGINT NOT NULL AUTO_INCREMENT, FullName VARCHAR(120) NOT NULL, ..., PRIMARY KEY (Id), INDEX IX_clients_FullName (FullName)) CHARSET=utf8mb4` | `await db.EnsureTableAsync<Client>();` |
| `ALTER TABLE clients ADD COLUMN Score INT NOT NULL DEFAULT 0` | Add `public int Score { get; set; }` to the class, then call `EnsureTableAsync<Client>()` again |
| `ALTER TABLE orders ADD CONSTRAINT FK_... FOREIGN KEY (CustomerId) REFERENCES customers (Id)` | `[ForeignKey(typeof(Customer))]` on the column, then `EnsureTableAsync<Order>()` |

`EnsureTableAsync` only ever **adds** tables, columns, indexes and foreign keys. It never drops or shrinks anything, so a renamed property can't delete live data. Details: [schema guide](schema-and-types.md).

---

## INSERT

| Raw SQL | BoltMySql |
|---|---|
| `INSERT INTO clients (FullName, Balance, ...) VALUES (@name, @bal, ...); SELECT LAST_INSERT_ID();` | `long id = await db.InsertAsync(client);` (also sets `client.Id`) |
| `INSERT INTO clients (...) VALUES (...), (...), (...)` | `await db.InsertManyAsync(clients);` (200 rows per statement by default) |
| `INSERT ... ON DUPLICATE KEY UPDATE FullName = VALUES(FullName), ...` | `await db.UpsertAsync(client);` |

---

## SELECT

| Raw SQL | BoltMySql |
|---|---|
| `SELECT * FROM clients WHERE Id = @id LIMIT 1` | `await db.FindAsync<Client>(id);` |
| `SELECT * FROM clients WHERE CenterId = @c AND IsActive = 1` | `await db.GetAsync<Client>(x => x.CenterId == c && x.IsActive);` |
| `... ORDER BY FullName ASC, CreatedAtUtc DESC` | `db.From<Client>().OrderBy(x => x.FullName).ThenByDesc(x => x.CreatedAtUtc)` |
| `... LIMIT 20 OFFSET 40` | `.Page(3, 20)` (or `GetPageAsync` / `.ToPageAsync()` to also get the total count) |
| `SELECT Id, FullName FROM clients` | `db.From<Client>().Select(x => new { x.Id, x.FullName }).ToListAsync()` |
| `WHERE FullName LIKE 'Juan%'` | `.Where(x => x.FullName.StartsWith("Juan"))` (`%` and `_` in your input are escaped for you) |
| `WHERE Id IN (1, 2, 3)` | `.Where(x => ids.Contains(x.Id))` |
| `WHERE Phone IS NULL` | `.Where(x => x.Phone == null)` |
| `WHERE YEAR(CreatedAtUtc) = 2026` | `.Where(x => x.CreatedAtUtc.Year == 2026)` |
| `SELECT COUNT(*) ...` / `SELECT 1 ... LIMIT 1` | `.CountAsync()` / `.ExistsAsync()` |
| `SELECT MAX(Balance) ...` (also `MIN`, `SUM`, `AVG`) | `.MaxAsync(x => x.Balance)` / `.MinAsync` / `.SumAsync` / `.AvgAsync` |

### JOIN

```sql
SELECT loans.Id, clients.FullName
FROM loans INNER JOIN clients ON loans.ClientId = clients.Id
WHERE clients.IsActive = 1
ORDER BY loans.StartDate DESC
LIMIT 50 OFFSET 0;
```

```csharp
var rows = await db.From<Loan>()
    .Join<Client>((l, c) => l.ClientId == c.Id)
    .Where((l, c) => c.IsActive)
    .OrderByDesc((l, c) => l.StartDate)
    .Page(1, 50)
    .Select((l, c) => new { l.Id, c.FullName })
    .ToListAsync();
```

### Parent with its children (no N+1)

```sql
SELECT * FROM customers WHERE ...;
SELECT * FROM orders WHERE CustomerId IN (1, 2, 3, ...);
-- then group the orders by CustomerId in your code
```

```csharp
var customers = await db.From<Customer>().Include(c => c.Orders).ToListAsync();
```

---

## UPDATE

| Raw SQL | BoltMySql |
|---|---|
| `UPDATE clients SET FullName = @n, Balance = @b, ... WHERE Id = @id` | `await db.UpdateAsync(client);` (all non-key columns) |
| `UPDATE loans SET Status = 2, PaidOffAtUtc = @now WHERE Id = @id AND Status = 1` | `await db.PatchAsync<Loan>(x => x.Id == id && x.Status == LoanStatus.Active, s => s.Set(x => x.Status, LoanStatus.PaidOff).Set(x => x.PaidOffAtUtc, DateTime.UtcNow));` |

`PatchAsync` doesn't need to read the row first. It is one `UPDATE` statement.

---

## DELETE

| Raw SQL | BoltMySql |
|---|---|
| `DELETE FROM clients WHERE Id = @id` | `await db.DeleteAsync<Client>(id);` |
| `DELETE FROM clients WHERE IsActive = 0 AND Balance = 0` | `await db.DeleteWhereAsync<Client>(x => !x.IsActive && x.Balance == 0m);` |

---

## Transactions

```sql
START TRANSACTION; INSERT ...; UPDATE ...; COMMIT;  -- ROLLBACK on error
```

```csharp
await db.TransactionAsync(async tx =>
{
    await tx.InsertAsync(payment);
    await tx.PatchAsync<Loan>(x => x.Id == payment.LoanId, s => s.Set(x => x.Status, LoanStatus.PaidOff));
}); // commits at the end, rolls back if anything throws
```

---

## Still need raw SQL? (GROUP BY, outer joins, reports)

```csharp
var totals = await db.RawQueryAsync<CenterTotal>(
    "SELECT CenterId, SUM(Balance) AS Total FROM clients WHERE IsActive = @active GROUP BY CenterId",
    new { active = true });
```

Values still go in as parameters (`@active`). Never build the SQL string from user input.

---

## Speed: what's fast and how to keep it that way

**What BoltMySql does for you:**
- Reads rows into objects with compiled delegates, built once per type. There's no per-row reflection and no change tracker, so materializing rows is close to hand-written `MySqlDataReader` code.
- Each call borrows a pooled connection and returns it straight away. Parallel calls are safe without a context factory.
- Turning a lambda into SQL takes microseconds. A database round trip takes milliseconds, so the round trip is what you optimize.

**What you control (biggest wins first):**
1. **Fewer round trips.** Use `Include` instead of a query per parent, `InsertManyAsync` instead of looping `InsertAsync`, and `PatchAsync`/`DeleteWhereAsync` instead of read-then-write.
2. **Fewer columns.** `Select(x => new { x.Id, x.FullName })` reads only those columns. It's a big win on tables with `[Text]` or `byte[]` columns.
3. **Indexes on what you filter and sort by.** Add `[Index]` to columns used in `Where`/`OrderBy` and to foreign key columns you `Include` by (MySQL adds those automatically for `[ForeignKey]`).
4. **Page big lists.** `.Page(n, size)` uses `LIMIT`/`OFFSET`. For very deep pages, filter by the last seen key instead (`.Where(x => x.Id > lastId).OrderBy(x => x.Id).Page(1, size)`).
5. **Wrap related writes in one transaction.** That uses one connection instead of one per statement, and the writes become all-or-nothing.

### Measure it yourself

[`benchmarks/BoltMySql.Benchmarks`](../benchmarks/BoltMySql.Benchmarks) runs the same four workloads (find by id, 100-row list, 200-row join into a DTO, single insert) through raw MySqlConnector (the baseline), Dapper, EF Core + Pomelo (`AsNoTracking`, pooled context factory) and BoltMySql, against one database.

```powershell
$env:BOLTMYSQL_BENCH_DB = "Server=localhost;User=root;Password=...;"   # an isolated server: a boltmysql_bench_* database is created and dropped
dotnet run -c Release --project benchmarks/BoltMySql.Benchmarks -- --filter "*"
```

Or run **Actions → Benchmarks → Run workflow** on GitHub, which uses the same MariaDB 10.11 as CI and writes the results table into the run summary. Numbers depend on the machine and network, so compare the ratios against the raw baseline, not the absolute times.
