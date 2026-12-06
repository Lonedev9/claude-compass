# Running the tests

Most tests need a real SQL Server, because constraints, collation, identity columns, transactions and permissions
must behave as in production. The tests never use a shared or hosted database: each test creates its own database
named `pgtest_<random>` and drops it afterwards. Point them at a **disposable** SQL Server only.

## Disposable SQL Server in Docker

```bash
export MSSQL_SA_PASSWORD="$(openssl rand -base64 24)Aa1!"   # generated, not stored anywhere
docker run -d --name pantrygo-sql -e ACCEPT_EULA=Y -e MSSQL_SA_PASSWORD -p 127.0.0.1:1433:1433 mcr.microsoft.com/mssql/server:2022-latest
```

```bash
export PANTRYGO_TEST_SQLSERVER="Server=127.0.0.1,1433;Database=master;User Id=sa;Password=$MSSQL_SA_PASSWORD;TrustServerCertificate=True"
cd pantrygo
dotnet test
```

Without `PANTRYGO_TEST_SQLSERVER`, the SQL Server tests are reported as **skipped** (not passed), and only the pure
unit tests run. A full run takes about two minutes.

Remove the container afterwards with `docker rm -f pantrygo-sql`.

## What runs against SQL Server

| Area | Tests |
|---|---|
| Schema | migrations apply, no model changes missing a migration, column collation, filtered unique indexes, `DataProtectionKeys` table |
| Ordering and rules | order placement, modifiers, sweetener rule, location snapshot, status rules, reports |
| Concurrency | 12 simultaneous status changes on one order (exactly one wins); 20 simultaneous orders (distinct IDs and tokens) |
| Text and time | case-insensitive search, Unicode (Arabic) names, `datetime2` UTC round trip without rounding |
| HTTP | sign-in, roles, antiforgery, the full ordering flow, dashboard, admin pages, Excel import/export, branded QR images |
| Startup | missing / SQLite / wrong-password connection strings give a 503 and `startup-error.txt` quickly, without logging the password; `/healthz` |
| Backup and restore | logical ZIP format and checksums, restore over HTTP with confirmation, IDs and passwords kept on a new database, identity numbering continues, 17 kinds of damaged or incompatible backups rejected, size limit, rollback after injected failures at three points, maintenance gate, legacy SQLite backups, a read/write-only database user (backup works, restore refused with a clear message) |
| Command line | `create-admin`, `create-admin-script` (the generated SQL creates a working account once), `migrate`, `check-db`, `backup`, `restore`, `transfer-sqlite` (from a `.db` and a ZIP, empty-database rule), `import-dataverse` with explicit IDs |
