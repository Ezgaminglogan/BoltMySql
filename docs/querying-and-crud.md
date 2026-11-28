# Querying, CRUD, Patch & Transactions

Every method below is on `IBoltSession`, which means it works identically on both `BoltDb` and the `tx` handle inside `db.TransactionAsync(...)`.

---

## Create (`InsertAsync` & `InsertManyAsync`)

```csharp
// Single insert — populates entity.Id automatically when [AutoIncrement] is set
var client = new Client { FullName = "Juan Dela Cruz", CenterId = 7, Balance = 1500m };
long newId = await db.InsertAsync(client); // client.Id == newId

// Guid primary keys — auto-generates Guid.NewGuid() if entity.Id == Guid.Empty
var item = new GuidItem { Title = "Invoice #1001" };
await db.InsertAsync(item); // item.Id is now populated

// High-speed batched multi-row insert (chunked by BoltOptions.InsertBatchSize)
int inserted = await db.InsertManyAsync(batchOfClients);
```

---

## Read (`FindAsync`, `FirstOrDefaultAsync`, `GetAsync`, `GetPageAsync`)

```csharp
// By primary key ([Key] required)
Client? one = await db.FindAsync<Client>(newId);

// First matching row (LIMIT 1)
Client? byPhone = await db.FirstOrDefaultAsync<Client>(x => x.Phone == "09171234567");

// Filtered + sorted list
List<Client> list = await db.GetAsync<Client>(
    where: x => x.CenterId == 7 && x.IsActive,
    orderBy: x => x.FullName,
    descending: false);

// Offset pagination with total count
PagedResult<Client> page = await db.GetPageAsync<Client>(
    page: 1,
    pageSize: 25,
    where: x => x.CenterId == 7,
    orderBy: x => x.CreatedAtUtc,
    descending: true);
// page.Items, page.TotalCount, page.Page, page.PageSize
```

---

## Fluent Query Builder (`From<T>()`)

`db.From<T>()` (and `tx.From<T>()`) wraps the exact same parameterized SQL engine and supports chaining multiple `.Where(...)` calls (combined with `AND`):

```csharp
var query = db.From<Loan>()
    .Where(x => x.CenterId == centerId)
    .Where(x => x.Status == LoanStatus.Active);

if (minAmount > 0)
    query.Where(x => x.Principal >= minAmount);

List<Loan> rows = await query
    .OrderByDesc(x => x.StartDate)
    .Page(1, 50)
    .ToListAsync();

// Other terminal methods on From<T>():
// .ToPageAsync(), .FirstOrDefaultAsync(), .CountAsync(), .ExistsAsync()
```

---

## Aggregates (`CountAsync`, `ExistsAsync`, `SumAsync`)

```csharp
long activeCount = await db.CountAsync<Client>(x => x.IsActive);
long allCount = await db.CountAsync<Client>();

bool phoneTaken = await db.ExistsAsync<Client>(x => x.Phone == "09171234567");

// Uses COALESCE(SUM(...), 0), so empty tables safely return 0m
decimal totalBalance = await db.SumAsync<Client>(
    selector: x => x.Balance,
    where: x => x.CenterId == 7 && x.IsActive);
```

---

## Update (`UpdateAsync` & `PatchAsync`)

### Full-row update (`UpdateAsync`)
Updates all non-key mapped columns matching `[Key]`:

```csharp
client.Balance = 2500m;
int rows = await db.UpdateAsync(client);
```

### Partial update (`PatchAsync`) — No Prior `SELECT` Needed
Updates only the columns you specify:

```csharp
int rows = await db.PatchAsync<Loan>(
    where: x => x.Id == loanId && x.Status == LoanStatus.Active,
    set: s => s
        .Set(x => x.Status, LoanStatus.PaidOff)
        .Set(x => x.PaidOffAtUtc, DateTime.UtcNow));
```

---

## Delete (`DeleteAsync` & `DeleteWhereAsync`)

```csharp
// Delete by primary key
int deleted = await db.DeleteAsync<Client>(clientId);

// Conditional bulk delete (never emits table alias — safe on MariaDB 10.4+)
int purged = await db.DeleteWhereAsync<Client>(x => !x.IsActive && x.Balance == 0m);
```

---

## Transactions (`TransactionAsync`)

`TransactionAsync` opens one connection + `MySqlTransaction`, commits automatically when your delegate finishes, and rolls back on any exception:

```csharp
// Void transaction
await db.TransactionAsync(async tx =>
{
    await tx.InsertAsync(payment);
    await tx.PatchAsync<Loan>(
        x => x.Id == payment.LoanId,
        s => s.Set(x => x.Status, LoanStatus.PaidOff));
});

// Returning a value from a transaction
long createdId = await db.TransactionAsync(async tx =>
{
    var id = await tx.InsertAsync(newClient);
    await tx.InsertAsync(new AuditLog { ClientId = id, Action = "Created" });
    return id;
});
```

> Always call methods on `tx` (not `db`) inside the callback so every statement participates in the same transaction.

---

## Supported `Where` Lambda Expressions

`WhereTranslator` is intentionally strict and **fails closed** (`NotSupportedException`) on unsupported constructs so queries never silently evaluate client-side.

| Pattern | Generated SQL |
|---|---|
| `x.CenterId == 7`, `!=`, `<`, `<=`, `>`, `>=` | `` `CenterId` = @p0 `` (also supports reversed `7 == x.CenterId` and column-to-column `x.A > x.B`) |
| `x.Phone == null` / `x.Phone != null` (including captured `null` variables) | `` `Phone` IS NULL `` / `` `Phone` IS NOT NULL `` |
| `x.PaidOffAtUtc.HasValue` / `!x.PaidOffAtUtc.HasValue` | `` `PaidOffAtUtc` IS NOT NULL `` / `` `PaidOffAtUtc` IS NULL `` |
| `x.IsActive` / `!x.IsActive` | `` `IsActive` = 1 `` / `` `IsActive` = 0 `` |
| `&&`, `||`, `!` | `(... AND ...)`, `(... OR ...)`, `NOT (...)` |
| `x.FullName.StartsWith(term)` | `` `FullName` LIKE @p0 ESCAPE '!' `` (`EscapeLike(term) + "%"`) |
| `x.FullName.EndsWith(term)` | `` `FullName` LIKE @p0 ESCAPE '!' `` (`"%" + EscapeLike(term)`) |
| `x.FullName.Contains(term)` | `` `FullName` LIKE @p0 ESCAPE '!' `` (`"%" + EscapeLike(term) + "%"`) |
| `ids.Contains(x.Id)` (`T[]`, `List<T>`, `HashSet<T>`, `IEnumerable<T>`) | `` `Id` IN (@p0, @p1, ...) `` (empty collection emits `1 = 0`) |
| `x.Status == LoanStatus.Active` | `` `Status` = @p0 `` (bound as integer) |

**Not supported in lambdas (throws `NotSupportedException`):**
- String transformations like `x.FullName.ToLower()`, `.Trim()`, `.Substring()`, or `Contains(str, StringComparison)`.
- Arithmetic inside predicates like `x.Balance + 10 > 100`.
- Date component accessors like `x.CreatedAtUtc.Year == 2026`.
- `[Ignore]` properties.

Use `RawQueryAsync` / `RawExecuteAsync` for complex SQL or multi-table joins.

---

## Parameterized Raw SQL Escape Hatch

For reports, `JOIN`s, or MySQL-specific functions, use `RawQueryAsync<T>` or `RawExecuteAsync` with named parameters (anonymous object or `Dictionary<string, object?>`):

```csharp
// Map results into a DTO (matches by column or property name, case-insensitive)
var summary = await db.RawQueryAsync<CenterSummary>(
    """
    SELECT CenterId, COUNT(*) AS ClientCount, SUM(Balance) AS TotalBalance
    FROM `clients`
    WHERE IsActive = @active
    GROUP BY CenterId
    """,
    new { active = true });

// Scalar queries work too
List<long> counts = await db.RawQueryAsync<long>(
    "SELECT COUNT(*) FROM `clients` WHERE CenterId = @centerId",
    new { centerId = 7 });

// Non-query raw command
int affected = await db.RawExecuteAsync(
    "UPDATE `clients` SET Balance = Balance + @delta WHERE Id = @id",
    new { delta = 50m, id = clientId });
```

> **Security rule:** Never use C# string interpolation (`$"... {userInput}"`) to inject values into raw SQL — always pass values via the `parameters` argument.
