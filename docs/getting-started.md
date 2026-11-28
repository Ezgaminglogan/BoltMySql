# Getting Started with BoltMySql

BoltMySql is a zero-ceremony MySQL & MariaDB micro-ORM targeting both `.NET Framework 4.6.2–4.8.1` (`netstandard2.0`) and `.NET 6/8/9/10` (`net8.0+`) via `MySqlConnector`.

---

## 1. Install BoltMySql

Install from NuGet:

```bash
dotnet add package BoltMySql
```

Or via Visual Studio Package Manager Console (works on both `.NET Framework 4.6.2–4.8.1` and `.NET 6/8/9/10`):

```powershell
Install-Package BoltMySql
```

If working from source, you can also add a direct project reference to `src/BoltMySql/BoltMySql.csproj`.

> `BoltMySql` brings in **only** `MySqlConnector` — no EF Core, no Pomelo, and no `ServerVersion.AutoDetect`.

---

## 2. Create a `BoltDb` Instance

`BoltDb` is **stateless and thread-safe**. Create it once and reuse it across your entire app (it manages connection pooling automatically via `MySqlConnector`).

```csharp
using BoltMySql;

// XAMPP / local MariaDB example
var db = new BoltDb("Server=localhost;Port=3306;Database=myapp;User=root;Password=;");
```

With optional configuration (`BoltOptions`):

```csharp
var db = new BoltDb(connectionString, new BoltOptions
{
    CommandTimeoutSeconds = 30,
    SlowQueryThresholdMs = 200, // log queries >= 200ms (0 = log all when Logger is set)
    Logger = msg => Console.WriteLine(msg), // logs SQL + timing only, never parameter values
    InsertBatchSize = 200
});
```

---

## 3. Setup by App Type

### WinForms / WPF (.NET Framework 4.6.2–4.8.1 or .NET 8/10)

Keep one static singleton instance — safe to call concurrently from background tasks and UI `async` event handlers:

```csharp
public static class AppDatabase
{
    public static BoltDb Db { get; } = new BoltDb(
        "Server=localhost;Database=myapp;User=root;Password=;");
}

// Inside a Form button click handler:
private async void btnLoad_Click(object sender, EventArgs e)
{
    var clients = await AppDatabase.Db.GetAsync<Client>(
        where: x => x.IsActive,
        orderBy: x => x.FullName);

    dataGridView1.DataSource = clients;
}
```

### ASP.NET Core / Blazor (.NET 8/9/10)

Register `BoltDb` as a **Singleton** (never `Scoped` — there is no `DbContext` or change tracker):

```csharp
// Program.cs
var cs = builder.Configuration.GetConnectionString("Default")!;
builder.Services.AddSingleton(new BoltDb(cs));
```

Inject `BoltDb` directly into Razor components, Minimal APIs, or services:

```csharp
app.MapGet("/clients", async (BoltDb db, CancellationToken ct) =>
    await db.GetAsync<Client>(where: x => x.IsActive, orderBy: x => x.FullName, ct: ct));
```

---

## 4. Define a Model & Sync the Table

Models are **plain POCOs** — no base class required:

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

Call `EnsureTableAsync<T>()` once at app startup:

```csharp
await db.EnsureTableAsync<Client>();
```

- Creates the table (`utf8mb4`) if it doesn't exist.
- Adds any new columns or indexes you later add to the C# class.
- **Never** drops tables, drops columns, or shrinks column sizes.

---

## Next Steps

- [Querying, CRUD, Patch & Transactions](querying-and-crud.md)
- [Schema, Attributes & Type Mapping](schema-and-types.md)
- [Troubleshooting & FAQ](troubleshooting.md)
