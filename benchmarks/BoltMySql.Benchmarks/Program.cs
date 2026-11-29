using BenchmarkDotNet.Running;

// dotnet run -c Release --project benchmarks/BoltMySql.Benchmarks -- --filter "*"
// Needs BOLTMYSQL_BENCH_DB pointing at an isolated MySQL/MariaDB server (never a live database).
BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
