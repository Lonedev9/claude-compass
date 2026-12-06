# Deploying PantryGo to myASP.NET shared hosting (.NET Pro plan, SQL Server)

This guide covers deploying PantryGo to a shared IIS host such as myASP.NET's .NET Pro plan, which includes a SQL Server
database. It needs no command-line access to the web server: every command below runs **on your own computer**
against the hosted database, or is replaced by a script you paste into the host's SQL tool.

> **Status: not yet verified on the target host.** Everything below was tested against SQL Server 2022 in a local
> container and with a Windows (`win-x64`) publish. Nothing here has been run on myASP.NET yet. The host's SQL Server
> version, the permissions of the database user, remote SQL access, the .NET versions installed, WebSockets and the
> control-panel tool names are **assumptions to confirm** (see the checklist in section 9). Do not treat the site as
> production-ready until sections 7 and 8 have been carried out on the host.

**Do not overwrite the existing trial site or database.** An incomplete trial deployment exists on the host and
returns HTTP 500. Deploy this version to a **new site or sub-domain and a new, empty database** first (section 2), and
keep the trial as it is until its logs have been read (section 8). The Power Pages site and its data are not affected
by any step in this guide.

## 1. What the site needs from the host

| Need | Why | Where to set it (names may differ in the control panel) |
|---|---|---|
| A SQL Server database and a database user that owns it (`db_owner`) | Tables are created by migrations at startup. Restore keeps record IDs, which needs `ALTER` on the tables. | Databases → MS SQL |
| ASP.NET Core in-process hosting (ASP.NET Core Module V2) | The site runs inside IIS. | Normally present on .NET hosting plans |
| Write permission for the site's account on `App_Data` | Logical backups, upload staging, `logs/startup-error.txt` | File Manager → permissions |
| WebSockets enabled | Live dashboard updates. Without them SignalR falls back to long polling, which still works but is slower. | IIS / site settings |
| One worker process per site (no web garden) | Restore maintenance mode, SignalR groups and rate limits are per process. | App-pool settings |
| HTTPS certificate for the site's host name | Sign-in cookies are HTTPS-only in production. | SSL / domains |

The application does **not** need: a writable site folder outside `App_Data`, the Windows registry, a user profile,
scheduled tasks, or a command prompt on the server.

## 2. Create a new database and site (do not reuse the trial)

1. In the control panel, create a **new** SQL Server database, for example `pantrygo_prod`, and a database user for it.
   Use a long generated password. Note the server name, database name, user and password: they go only into
   `appsettings.Secrets.json` (section 4), never into source control, e-mail or chat.
2. If the panel offers it, allow **remote access** to this database from your own IP address. You need it to run
   `migrate`, `check-db`, `create-admin` and `transfer-sqlite` from your computer. If remote access is not available,
   use the alternatives in sections 5 and 6.
3. Create a **new** site or sub-domain (for example `pantry-new.example.com`). Leave the trial site and its database untouched.

## 3. Build the package (on your computer)

Prerequisite: the .NET 10 SDK.

```bash
cd pantrygo
dotnet publish src/PantryGo.Web -c Release -r win-x64 --self-contained true -o publish/myaspnet
```

- **Self-contained** is recommended: the package carries the .NET 10 runtime (about 130 MB, 390 files), so it does not
  depend on which .NET versions the host has installed. The IIS module it needs (ASP.NET Core Module V2) is part of IIS
  hosting for .NET and is normally already present.
- If the host confirms that the **ASP.NET Core 10 runtime** is installed, a framework-dependent package (about 24 MB)
  also works: use `--self-contained false`.
- The package contains `web.config` (in-process hosting, `ASPNETCORE_ENVIRONMENT=Production`, WebSockets on,
  `App_Data` and `appsettings.Secrets.json` hidden from requests). It never contains a database, keys,
  `App_Data` or `appsettings.Secrets.json`.

Before uploading, copy `deploy/myaspnet/appsettings.Production.json` into `publish/myaspnet/` and set
`PublicBaseUrl` to the site's final HTTPS address.

## 4. Connection string and other secrets

The connection string is read, in this order (later wins), from:

1. `appsettings.json` and `appsettings.Production.json` (no connection string: these files are in source control);
2. **`appsettings.Secrets.json`** in the site folder, or the file named by the environment variable `PANTRYGO_SECRETS_FILE`;
3. environment variables, for example `ConnectionStrings__PantryGo`.

On shared hosting, use `appsettings.Secrets.json`:

1. Copy `deploy/myaspnet/appsettings.Secrets.example.json` to a local file named `appsettings.Secrets.json`, fill in
   the real values, and upload it to the site's root folder (next to `PantryGo.Web.dll`) with the control panel's
   file manager or FTP.
2. Protection in place:
   - IIS refuses to serve it (`hiddenSegments` in `web.config`, verified: a request returns 404).
   - ASP.NET Core serves static files only from `wwwroot`, so it is not reachable that way either.
   - `dotnet publish` never includes it, and `.gitignore` excludes it, so a redeploy does not overwrite or publish it.
   - The application never writes the connection string or password to a log, error page or `startup-error.txt`
     (tested). Commands print only "server, database, user".
3. Limits: the file is plain text on the host's disk, readable by the site's account and by the host. Use a database
   user that only has access to this database, and change its password if the file is ever exposed. If the host lets
   you store files **above** the web root, put the file there and set `PANTRYGO_SECRETS_FILE` to its path in
   `web.config` instead (then it is outside the site folder entirely).

Example connection string (placeholders):

```
Server=<sql-server-host>;Database=<database>;User Id=<user>;Password=<password>;Encrypt=True;TrustServerCertificate=True;MultipleActiveResultSets=False
```

`Encrypt=True` with `TrustServerCertificate=True` encrypts the connection but does not validate the server certificate.
If the host's SQL Server presents a certificate trusted by Windows, remove `TrustServerCertificate=True`.

### Data Protection keys (sign-in cookies, form tokens)

By default the keys are stored **in the database** (`DataProtectionKeys` table), so they survive app-pool recycles,
redeploys and moves between servers of the host; nobody is signed out when the site restarts. Settings:

| Key | Default | Meaning |
|---|---|---|
| `PantryGo:DataProtection:KeyStore` | `Database` | `Database`, or `FileSystem` (`App_Data/keys`, encrypted with DPAPI on Windows; only for a dedicated server). |
| `PantryGo:DataProtection:CertificatePath` / `CertificatePassword` | empty | Optional PFX used to encrypt the keys at rest. Whether the host allows loading a PFX is **unverified**; leave empty unless tested. |

Without a certificate, the keys in the database are not encrypted: anyone who can read the database could forge sign-in
cookies. That is the same trust boundary as the password hashes in the same database. Keys are **not** included in
logical backups, and a restore never replaces them.

## 5. Database schema

Choose one:

- **A. Automatic (default).** `PantryGo:AutoMigrate` is `true`: the site creates or upgrades the tables when it
  starts. The database user needs `db_owner` (or `db_ddladmin`). This is what the tests use.
- **B. From your computer**, if remote SQL access is allowed:
  ```bash
  # put the HOSTED connection string in src/PantryGo.Web/appsettings.Secrets.json (git-ignored), or:
  export ConnectionStrings__PantryGo='<hosted connection string>'   # PowerShell: $env:ConnectionStrings__PantryGo = '...'
  dotnet run --project src/PantryGo.Web -c Release -- migrate
  dotnet run --project src/PantryGo.Web -c Release -- check-db
  ```
- **C. In the host's SQL tool** (no remote access needed): open `deploy/sql/PantryGo-schema.sql`, run it in the new
  database. It is idempotent (verified by applying it twice) and sets `QUOTED_IDENTIFIER ON`, which the filtered
  indexes need. Then set `PantryGo:AutoMigrate` to `false` in `appsettings.Production.json` if the site's user may not
  change the schema. The site creates the two roles (Admin, Staff) at its first start.

`check-db` prints the SQL Server version, the database collation and compatibility level, pending migrations, and
whether the user can restore backups (`ALTER`), run `BACKUP DATABASE`, and use snapshot isolation. PantryGo sets the
collation of its name columns explicitly (`Latin1_General_100_CI_AS`, case-insensitive), so the database's default
collation does not change search behaviour. EF Core generates SQL for compatibility level 130 (SQL Server 2016) or
later; if `check-db` shows a lower level, set `PantryGo:SqlCompatibilityLevel` to that value.

Optional: `ALTER DATABASE CURRENT SET ALLOW_SNAPSHOT_ISOLATION ON` (needs `db_owner`) lets logical backups read a
consistent snapshot without blocking orders. Without it, a backup reads in a SERIALIZABLE transaction and briefly
delays writes (milliseconds to seconds for this data size).

## 6. Data and the first administrator

There is no setup page, no default account and no default password. Use one of these, all done **from your computer**:

- **Transfer existing data** from the SQLite version, including accounts and password hashes:
  see [DATA-MIGRATION.md](DATA-MIGRATION.md). Existing administrators keep their passwords.
- **New administrator with remote SQL access:**
  ```bash
  dotnet run --project src/PantryGo.Web -c Release -- create-admin --username <name> --email <email>
  ```
  The password is prompted for (not echoed), checked against the policy and stored only as a hash.
- **New administrator without remote SQL access:**
  ```bash
  dotnet run --project src/PantryGo.Web -c Release -- create-admin-script --username <name> --out admin.sql
  ```
  This needs no database connection. It writes a one-time T-SQL script containing the password **hash** (never the
  password). After the site has started once (so the tables and roles exist), run the script in the host's SQL tool,
  then delete it. It refuses to run if an administrator already exists or the user name is taken, and does everything
  in one transaction. Tested: the generated account signs in on the real site.

## 7. Upload and first start

1. Upload the contents of `publish/myaspnet/` to the new site's root (FTP or the panel's deploy tool).
   **Do not** use any "delete files at destination that are not in the package" option: it would delete `App_Data`
   (backups) and `appsettings.Secrets.json`.
2. Upload `appsettings.Secrets.json` (section 4).
3. In the file manager, give the site's account **write** permission on `App_Data` (create the folder if needed).
4. App-pool settings, if the panel exposes them: .NET CLR version *No Managed Code*, pipeline *Integrated*,
   one worker process, 64-bit. Idle time-out and recycling are harmless (keys are in the database).
5. Open `https://<site>/healthz`. It answers `ok` when the database is reachable and ready, otherwise `unavailable`
   (503) without details.
6. Open the site, sign in, and check **Admin → Backup & Restore**: the *Full SQL Server backups* card shows whether the
   user is `db_owner` and whether restore is possible; a warning appears if `App_Data` is not writable or permissions
   are missing.
7. Carry out the acceptance checks in section 9 on the host.

## 8. When the site returns an error

This version reports a database or configuration problem as **HTTP 503** with a short message, and writes the reason
(never the password) to **`App_Data/logs/startup-error.txt`**, which you can open in the file manager. It does not
crash with HTTP 500.30 for those problems. A login failure is reported in seconds (it is not retried for a minute).

If the site still returns **HTTP 500.x**, the process did not get as far as PantryGo's code. To find out why:

1. In `web.config`, set `stdoutLogEnabled="true"`, create a `logs` folder in the site root, give the site write access
   to it, and recycle the site. The file `logs/stdout_*.log` then contains the startup output.
2. Read the IIS sub-status if the host shows it: **500.19** (invalid `web.config` or a module the server does not
   have), **500.30** (the app failed to start), **500.31** (the ASP.NET Core runtime the package needs is missing:
   publish self-contained), **500.32/500.35** (bitness or more than one in-process app in the same app pool), **502.5**
   (out-of-process start failure).
3. Turn `stdoutLogEnabled` off again afterwards (the file is not rotated).

### About the existing trial deployment's HTTP 500

The cause of the trial's HTTP 500 is **not known**: its logs have not been read. Plausible causes, none confirmed:

| Hypothesis | How this package addresses it |
|---|---|
| The ASP.NET Core 10 runtime is not installed on the host (500.31 / 500.30) | Self-contained publish carries the runtime. |
| The SQLite version could not create or write `pantrygo.db` in `App_Data` (no write permission) | No database file any more; the database is SQL Server. |
| Data Protection keys folder not writable / no user profile for DPAPI | Keys are stored in SQL Server by default. |
| Missing or wrong configuration (for example a `D:\PantryGoData` path from `deploy/appsettings.Production.json`, which is for a dedicated server) | `deploy/myaspnet/appsettings.Production.json` uses the default `App_Data` path; configuration problems give a 503 and `startup-error.txt` instead of a crash. |
| More than one in-process app in one app pool, or a 32/64-bit mismatch (500.35/500.32) | Not addressed by code: check the app-pool settings. |

To confirm the cause, read the trial site's `logs/stdout_*.log` (after enabling it as above) or the host's error log,
without redeploying over it.

## 9. Acceptance checklist on the host (before calling it production-ready)

Record the results (date, who, outcome) in `docs/PROGRESS.md`.

- [ ] `check-db` (or `/healthz` plus the Backup page) against the hosted database: SQL Server version and
      compatibility level ≥ 130, schema up to date, `db_owner` yes, restore allowed.
- [ ] Remote SQL access from your computer works, or `create-admin-script` / `PantryGo-schema.sql` were used instead.
- [ ] Data transfer (if any) completed with "Verified: row counts … match"; legacy users can sign in.
- [ ] Customer ordering on a phone through a printed or on-screen QR code (HTTPS).
- [ ] Operator dashboard receives a new order **without reload**; in the browser's developer tools the
      `/hubs/orders` connection is a WebSocket (otherwise note "long polling").
- [ ] Status changes from two devices at once: one wins, the other sees "This order was updated by someone else".
- [ ] Excel export and import of rooms and seats; branded QR image upload and download.
- [ ] Consumption report.
- [ ] **Backup:** download a backup ZIP; a server backup appears under *Backups on the server*.
- [ ] **Restore on the host:** restore a backup into the site (or into a second, empty test database configured for a
      second test site) and check the counts; then restore the `pre-restore-…` file to undo it. Restore needs `ALTER`;
      if the page shows *Restore is not possible on this server*, record which permission is missing and use the
      host's database restore instead.
- [ ] **Host-level database backup:** create a backup in the control panel and, if offered, restore it into a test
      database. Whether `.bak` files can be downloaded or uploaded is a host feature: record what is available.
- [ ] App-pool recycle (or the panel's "restart"): users stay signed in.
- [ ] Redeploy the same package: `App_Data` and `appsettings.Secrets.json` survive.
- [ ] Only after all of the above: switch DNS / bindings. (Not part of this task.)

## 10. Upgrades

1. Download a backup from **Admin → Backup & Restore** (and make a host-level database backup).
2. Upload the new package over the site, without deleting extra files.
3. Recycle the site. Pending migrations are applied at startup (or run `migrate` from your computer, or the regenerated
   `deploy/sql/PantryGo-schema.sql`, when `AutoMigrate` is `false`).
