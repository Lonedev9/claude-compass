# PantryGo (ASP.NET Core)

This is an ASP.NET Core replacement for the PantryGo Power Pages site.

- **Customers** scan a QR code at their desk or room, then order drinks anonymously.
- **Pantry staff** see each pantry's orders live on a dashboard and move them through New → In Progress → Completed or Cancelled.
- **Administrators** manage locations, menus, users and QR codes, and run the consumption report. They can also import and export rooms and seats with Excel, upload branded QR images, and download or restore backups.

| | |
|---|---|
| Runtime | .NET 10 (LTS), ASP.NET Core MVC + Razor, SignalR |
| Data | SQLite through EF Core 10 migrations (bundled SQLite 3.53.3) |
| Sign-in | Local accounts (ASP.NET Core Identity), roles **Admin** and **Staff**, no self-registration |
| Hosting target | Windows Server + IIS (in-process, ASP.NET Core Module V2) |
| Extra packages | QRCoder (QR generation), ZXing.Net + StbImageSharp (decoding uploaded branded QR images; fully managed, no native imaging library). Excel files are read and written without third-party libraries. |

Other documents:
- [docs/SOURCE-INVENTORY.md](docs/SOURCE-INVENTORY.md): what the Power Pages export contains and how each part maps to this app.
- [docs/OPERATIONS.md](docs/OPERATIONS.md): first administrator, users, QR links and branded QR images, Excel import/export, backups and restore.
- [docs/DATA-IMPORT.md](docs/DATA-IMPORT.md): the Dataverse export needed for the real buildings, rooms and menu, and how to import it.
- [docs/DEPLOY-IIS.md](docs/DEPLOY-IIS.md): Windows Server / IIS deployment.
- [docs/FINAL-REPORT.md](docs/FINAL-REPORT.md): what works, what was tested, gaps, and the information needed before go-live.
- [docs/PROGRESS.md](docs/PROGRESS.md): build log and checkpoints.

## Run it locally

Prerequisite: the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (10.0.100 or later).

```bash
cd pantrygo
dotnet build
```

1. Create the database and add **sample** data. This is for local testing only, and the command refuses without `--yes`:

```bash
dotnet run --project src/PantryGo.Web -- seed-demo --yes
```

2. Create your administrator. You will be asked for a password, which is not echoed. Choose your own password: there is no default.

```bash
dotnet run --project src/PantryGo.Web -- create-admin --username yourname --email you@example.com
```

3. Start the site:

```bash
dotnet run --project src/PantryGo.Web --launch-profile http
```

Then open http://localhost:5294 and sign in with the account you created.

The site follows the look of the Power Pages site: the green Msheireb Properties header and footer, list pages
styled like the Power Pages entity lists, and the Order Now, Order Confirmation, Operator Dashboard and Pantry Config
pages laid out like their Power Pages templates. Pages to try:

| Page | URL |
|---|---|
| Staff home | http://localhost:5294/ |
| A list page, e.g. Building List | http://localhost:5294/Admin/Buildings |
| Operator dashboard for pantry 1 | http://localhost:5294/Order/operator-dashboard?PantryID=1 |
| Pantry Config | http://localhost:5294/Order/Pantry-Config |
| Customer ordering | open a room's QR page (below) and choose **Open order page** |

To act as a customer, go to **Master → Rooms / Locations**, choose **Print QR** for a room, then choose **Open order page** under the code. A phone on the same network works if you start the site with `--urls http://0.0.0.0:5294`.

Local data lives in `src/PantryGo.Web/App_Data/`: the database, Data Protection keys and backups. Git ignores this folder and it is never published.

## Tests

```bash
cd pantrygo
dotnet test
```

There are 148 tests: unit tests for rules, service tests on real SQLite, HTTP integration tests through the full middleware pipeline, Dataverse import tests (synthetic data), CLI tests, and tests for Excel import/export, branded QR verification, and backup/restore (including damaged backups and rollback after an injected failure). See the final report for coverage.

## Command line

Run these against the deployed app with `PantryGo.Web.exe <command>`, or locally with `dotnet run --project src/PantryGo.Web -- <command>`. Each command prints the database file it is using.

| Command | What it does |
|---|---|
| `create-admin --username <u> --email <e> [--display-name <n>] [--password-stdin] [--additional]` | Creates an Administrator. Prompts for the password (not echoed), or reads one line from stdin with `--password-stdin`. Refuses if an administrator already exists, unless `--additional` is given. |
| `migrate` | Applies database migrations, then exits. |
| `backup [--out <file.db\|file.zip>]` | Takes a consistent online copy of the database and runs `PRAGMA integrity_check` on it. With a `.zip` name, writes the same backup ZIP as the browser download. |
| `restore --file <backup.zip\|backups file name> [--yes]` | Offline restore, **with the site stopped**. Validates the backup and shows the before/after counts; with `--yes`, it saves a pre-restore copy, restores, migrates and rolls back on failure. See [OPERATIONS.md](docs/OPERATIONS.md#5-restore). |
| `seed-demo --yes` | Adds sample data, only when the database has no master data. Not for production. |
| `import-dataverse --source <data.zip\|data.xml\|folder> [--images <folder>] [--dry-run]` | Imports buildings, floors, pantries, rooms, seats and the menu (with photos) from a Dataverse export, keeping the Dataverse IDs. Backs up first, all-or-nothing, never touches accounts or orders. See [DATA-IMPORT.md](docs/DATA-IMPORT.md). |
| `help` | Lists the commands. |

## Configuration

Settings come from `appsettings.json`, then `appsettings.{Environment}.json`, then environment variables. In environment variables, use `__` for nesting, for example `PantryGo__PublicBaseUrl`.

| Key | Default | Meaning |
|---|---|---|
| `ConnectionStrings:PantryGo` | `Data Source=pantrygo.db` | SQLite database. A relative path is resolved against `DataDirectory`. |
| `PantryGo:DataDirectory` | `<app>/App_Data` | Folder for the database, `keys/`, `backups/` and `staging/` (short-lived uploads for imports and restores). **In production, set an absolute path outside the site folder.** |
| `PantryGo:PublicBaseUrl` | *(request URL)* | Absolute URL encoded into QR codes, e.g. `https://pantry.example.com`. **Set this before printing QR codes.** |
| `PantryGo:TimeZone` | *(server local)* | Windows or IANA time-zone ID. It defines "today" on the dashboard and the report's date ranges (production: `Arab Standard Time`, UTC+3). |
| `PantryGo:AutoMigrate` | `true` | Apply pending migrations at startup. |
| `PantryGo:UseHttpsRedirection` | `true` | Redirect HTTP to HTTPS (false in Development). |
| `PantryGo:KnownProxies` | `[]` | IP addresses of a reverse proxy/load balancer whose `X-Forwarded-For`/`-Proto` headers are trusted. Leave empty when IIS faces clients directly. |
| `PantryGo:SessionHours` | `12` | Sliding staff sign-in lifetime. |
| `PantryGo:OrderRateLimitPerMinute` | `20` | Order submissions per client IP per minute. |
| `PantryGo:LoginRateLimitPerMinute` | `10` | Sign-in attempts per client IP per minute (accounts also lock after 5 failures for 15 minutes). |
| `PantryGo:DashboardRefreshSeconds` | `30` | Dashboard polling fallback. Live updates use SignalR. |
| `PantryGo:ConfirmationCountdownSeconds` | `30` | How long the confirmation page shows before it auto-closes. |
| `PantryGo:MaxLinesPerOrder` / `MaxQuantityPerLine` | `30` / `20` | Order size limits. |
| `PantryGo:MaxImageBytes` | `2097152` | Largest menu image upload (JPEG, PNG, GIF or WebP, checked by file content) and branded QR image upload (PNG or JPEG). |
| `PantryGo:MaxBackupUploadMegabytes` | `256` | Largest backup ZIP accepted for a restore. If you raise it, also raise `maxAllowedContentLength` for `Admin/Backup/Upload` in `web.config`. |

## Project layout

```
pantrygo/
  src/PantryGo.Web/
    Controllers/          customer (Order), staff (Dashboard, Orders), admin (Admin/*, Users, Reports, PantryConfig)
    Services/             ordering, menu, modifier rules, status rules, QR, reports, time zone
    Data/                 EF Core context and migrations
    Domain/               entities and enums (keys match the Dataverse auto-numbers)
    Infrastructure/       CLI commands, Dataverse import, middleware (security headers, forced password change), demo data
    Views/, wwwroot/      Razor views, CSS, JavaScript, the MPD logo and self-hosted Inter/Poppins fonts (no CDNs; strict Content-Security-Policy)
    web.config            IIS settings (in-process hosting)
  tests/PantryGo.Tests/   xUnit tests
  docs/
```

## Changing the database schema

```bash
dotnet tool restore
dotnet ef migrations add <Name> --project src/PantryGo.Web --output-dir Data/Migrations
```

The site applies migrations at startup unless `PantryGo:AutoMigrate` is false. In that case, run `PantryGo.Web.exe migrate`.
