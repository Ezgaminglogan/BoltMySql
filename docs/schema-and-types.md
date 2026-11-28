# Schema, Attributes & Type Mapping

## Mapping Attributes

All attributes live in the `BoltMySql` namespace. Table, column, and index names are strictly validated against `^[A-Za-z_][A-Za-z0-9_]*$` at map time.

| Attribute | Target | Description |
|---|---|---|
| `[Table("name")]` | Class / Struct | Overrides the MySQL table name (defaults to the CLR type name). |
| `[Column("name")]` | Property | Overrides the MySQL column name (defaults to the property name). |
| `[Key]` | Property | Marks the single primary key (required by `FindAsync`, `UpdateAsync`, `DeleteAsync`). |
| `[AutoIncrement]` | Property | Adds `AUTO_INCREMENT` (requires `[Key]` and type `int`, `long`, or `short`). `InsertAsync` populates the property back via `LAST_INSERT_ID()`. |
| `[Required]` | Property | Marks a reference-type column as `NOT NULL`. |
| `[MaxLength(n)]` | Property | Sets `VARCHAR(n)` for `string` properties (default is `VARCHAR(255)`). |
| `[Text]` / `[Text(Long = true)]` | Property | Maps `string` to `TEXT` or `LONGTEXT`. |
| `[Precision(p, s)]` | Property | Maps `decimal` to `DECIMAL(p,s)` (default is `DECIMAL(18,2)`). |
| `[Index(name?)]` | Property | Adds a non-unique index (default name: `IX_{Table}_{Column}`). |
| `[UniqueIndex(name?)]` | Property | Adds a unique index (default name: `UX_{Table}_{Column}`). |
| `[Ignore]` | Property | Excludes a read/write property from schema generation and SQL mapping. Read-only computed properties (no public setter) are skipped automatically. |

---

## CLR to MySQL Type Mapping

| C# Type | MySQL / MariaDB Column | Notes |
|---|---|---|
| `int` / `int?` | `INT` | `NOT NULL` unless nullable |
| `long` / `long?` | `BIGINT` | Recommended for `[Key, AutoIncrement]` |
| `short` / `byte` | `SMALLINT` / `TINYINT UNSIGNED` | |
| `bool` | `TINYINT(1)` | Reads `bool`, `sbyte`, `0`/`1` cleanly |
| `decimal` | `DECIMAL(18,2)` | Override with `[Precision(p, s)]` |
| `double` / `float` | `DOUBLE` / `FLOAT` | |
| `string` | `VARCHAR(255)` | Override with `[MaxLength(n)]` or `[Text]` / `[Text(Long = true)]` |
| `Guid` | `CHAR(36)` | Stored as canonical 36-char hyphenated string; auto-generated on `InsertAsync` if `[Key]` is `Guid.Empty` |
| `DateTime` | `DATETIME(6)` | Microsecond precision |
| `DateTimeOffset` | `DATETIME(6)` | Converted to UTC on write, restored as UTC on read |
| `DateOnly` (`net8.0+`) | `DATE` | Available on `net8.0` and newer |
| `enum` | `INT` | Stored and queried as underlying integer |
| `byte[]` | `LONGBLOB` | Binary payloads |

---

## How `EnsureTableAsync<T>()` Works (Additive-Only Safety)

`EnsureTableAsync<T>()` is safe to run on every application startup:

1. Runs `CREATE TABLE IF NOT EXISTS ... ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;` including `PRIMARY KEY` and all declared indexes.
2. Queries `INFORMATION_SCHEMA.COLUMNS` for the current database and runs `ALTER TABLE ... ADD COLUMN ...` for any mapped C# property missing from the live table (supplying safe fallback defaults when adding `NOT NULL` columns to tables that already have rows).
3. Queries `INFORMATION_SCHEMA.STATISTICS` and runs `CREATE [UNIQUE] INDEX ...` for any missing indexes.

**What it will NEVER do:**
- Never drops tables or columns.
- Never alters or shrinks existing column lengths/types.
- Never deletes existing indexes.

If you rename or remove a property, the old column stays untouched in MySQL so live production data is never lost. Perform destructive cleanup explicitly via a controlled migration script or `RawExecuteAsync`.

---

## Relationships (`[ForeignKey]`)

Put `[ForeignKey(typeof(Parent))]` on the child's column. Navigation properties (another entity, or a `List<T>` / `ICollection<T>` / `IEnumerable<T>` of entities) are never columns; you fill them with `Include` ([querying guide](querying-and-crud.md#related-rows-include)).

```csharp
[Table("customers")]
public class Customer
{
    [Key, AutoIncrement] public long Id { get; set; }
    [Required, MaxLength(80)] public string Name { get; set; } = "";
    public List<Order> Orders { get; set; } = new();     // navigation: not a column
}

[Table("orders")]
public class Order
{
    [Key, AutoIncrement] public long Id { get; set; }
    [ForeignKey(typeof(Customer))] public long CustomerId { get; set; }
    public decimal Amount { get; set; }
    public Customer? Customer { get; set; }               // navigation: not a column
}

await db.EnsureTableAsync<Customer>();   // parent first
await db.EnsureTableAsync<Order>();      // adds FK_orders_CustomerId
```

- `EnsureTableAsync` adds a missing `FOREIGN KEY` named `FK_{table}_{column}`. It never drops one and never uses `ON DELETE CASCADE`. Deleting a customer that still has orders fails, so data isn't silently removed.
- **Order matters:** if the parent table doesn't exist yet, you get a clear `InvalidOperationException` telling you which `EnsureTableAsync` to call first.
- **Types must match:** the column type must equal the parent key's type (`long` ↔ `long`). A mismatch such as `int` vs `long` throws before anything is sent to the server.
- **Existing bad data:** adding the constraint to a table that already has orphan rows fails with the server's error. Fix the data, then run `EnsureTableAsync` again.
- **Without the attribute:** a column named `CustomerId` still works for `Include` by naming convention, but no constraint is created.

---

## Performance Notes

- **Zero per-row reflection:** `CompiledMapper<T>` compiles `System.Linq.Expressions` delegates once per entity type for `DbDataReader → T`, property getters, and key assignment.
- **Zero change tracker:** Entities are plain objects returned immediately with no identity map or snapshot overhead.
- **Connection pooling:** Each top-level call on `BoltDb` opens a pooled `MySqlConnection` and disposes it immediately when done. Use `TransactionAsync` when multiple writes must succeed or fail atomically.
