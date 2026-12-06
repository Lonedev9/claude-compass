# PantryGo ASP.NET Core replacement: final report

Date: 2026-12-03, updated 2026-12-04 (look and feel, Dataverse import; Excel import/export, backup and restore, branded QR images)
and 2026-12-06 (**conversion to Microsoft SQL Server** for myASP.NET shared hosting, §0). Branch `claude/bold-ride-43vnzk`.

**Summary.** The replacement is implemented on SQL Server, builds without warnings, passes 166 automated tests against
a real SQL Server 2022, and was exercised end to end in a real browser on data transferred from the SQLite version. It
has **not** been deployed to myASP.NET (or any IIS server), not loaded with real data, and not reviewed by users. SQL
Server behaviour, permissions and recovery have **not** been tested on the target host, so it is **not production-ready**;
it is ready for a staging trial on the host. The existing Power Pages application and its data were not touched, and
the existing trial deployment on myASP.NET was not modified.

## 0. SQL Server conversion (2026-12-06)

**What changed**

| Area | Before (SQLite) | Now (SQL Server) |
|---|---|---|
| Provider and schema | EF Core SQLite, 2 migrations, `COLLATE NOCASE` | EF Core SQL Server, one new migration `InitialSqlServer` (same tables, keys and relationships), `nvarchar`, `datetime2`, `varbinary(max)`, filtered unique indexes, explicit column collation `Latin1_General_100_CI_AS` for case-insensitive names regardless of the database default |
| Connection | file path in `appsettings.json` | connection string only in `appsettings.Secrets.json` (git-ignored, never published, hidden by `web.config`), `PANTRYGO_SECRETS_FILE`, or an environment variable; never logged |
| Startup | migrations, crash on failure (HTTP 500.30) | fast connection probe, migrations (or a refusal if `AutoMigrate` is off and the schema is old), roles, server facts; on failure a **503** and `App_Data/logs/startup-error.txt` with the reason and a hint; `/healthz` |
| Data Protection keys | files under `keys/` (DPAPI) | database table `DataProtectionKeys` (optional certificate encryption); survive recycles, redeploys and server moves on shared hosting |
| Backup | SQLite online backup of the file, ZIP with `pantrygo.db` | **logical** backup: every table as JSON in one consistent read (SNAPSHOT or SERIALIZABLE), SHA-256 per table; no `.bak` buttons (the site cannot reach the SQL Server's disk on shared hosting) |
| Restore | file swap with rollback copy | validation of every row and relationship, live permission check (`ALTER` needed to keep IDs), pre-restore logical backup, then **one SQL Server transaction** (delete all, bulk copy with identity values, constraints checked); any failure rolls back; legacy SQLite ZIPs accepted |
| SQLite data | — | `transfer-sqlite` (from `.db` or an old backup ZIP; empty target only; IDs and password hashes kept; counts verified); also via the web restore of an old ZIP |
| First administrator | `create-admin` on the server | `create-admin` from your own computer against the hosted database, or `create-admin-script` (T-SQL with the hash only, for the host's SQL tool). No setup page, no default password. |
| Imports with explicit IDs | plain inserts | `SET IDENTITY_INSERT` within the same transaction |
| Commands | ran on the server | run from your own computer: `check-db`, `migrate`, `backup`, `restore`, `transfer-sqlite`, `create-admin(-script)`, `import-dataverse`, `seed-demo` |
| Package | framework-dependent | self-contained `win-x64` recommended (no dependency on the host's .NET versions); `deploy/myaspnet/` settings; `deploy/sql/PantryGo-schema.sql` for hosts where the site may not change the schema |

**Design decisions**

- **No automatic retry on transient SQL errors** (`EnableRetryOnFailure` is off). Retrying would re-run explicit
  transactions and could duplicate an order whose commit result was lost. A failed request shows an error; the customer
  or operator can try again.
- **Concurrency:** status changes stay optimistic (`UPDATE … WHERE Status = @expected`): 12 simultaneous changes on one
  order produce exactly one winner (tested). Orders are inserted in one transaction each; 20 simultaneous orders get
  distinct IDs and tokens (tested). IDs come from `IDENTITY` columns.
- **Time:** all stored times are UTC in `datetime2(7)` (round trip exact, tested). The business time zone is applied
  only for display and reports, as before.
- **Limits checked:** name columns are `nvarchar(850)` as in the source and are not index keys (only Identity's 256-character
  normalized names are), so SQL Server's index key size limit is not reached; images are `varbinary(max)` with the existing
  2 MB upload limit; backups and transfers check maximum lengths before writing.
- **SQL compatibility level 130** (SQL Server 2016+) by default; configurable because the host's level is unknown.

**Verified here** (SQL Server 2022 Developer in a disposable container; Linux build; `win-x64` publish inspected)

- 166 automated tests pass, 0 skipped (list in §2). Without `PANTRYGO_TEST_SQLSERVER` the database tests are reported as skipped (80 entries), not passed.
- `dotnet list package --vulnerable --include-transitive`: no known vulnerable packages (EF Core 10.0.15, Microsoft.Data.SqlClient 6.1.7).
- Manual run of the published site on SQL Server: legacy data transferred with the CLI (dry run, then `--yes`, counts
  verified); sign-in with the transferred administrator's old password; phone-sized ordering; the dashboard received the
  new order **without reload over a WebSocket**; admin pages, report, backup page with live permission summary, backup
  download; new order ID continued after the transferred IDs; Arabic names displayed; zero browser console errors;
  `appsettings.Secrets.json` returns 404 over HTTP.
- Startup with no connection string, a SQLite connection string, or a wrong password: 503 plus a clear
  `startup-error.txt` within seconds, password never written (tests). Before the fix, a wrong password delayed startup
  by 61 s because EF Core retries login failures; the site now probes the connection directly.
- `deploy/sql/PantryGo-schema.sql` applied twice to an empty database (idempotent); the app then reports the schema up to date.
- A bug found and fixed during testing: two server backups in the same second had the same file name, so a restore
  retried right after a failed one was refused. Names are now unique and backups are written under a temporary name first.

**Not verified (needs the target host)**

1. The myASP.NET SQL Server version, compatibility level, collation and the database user's permissions (`db_owner`?
   `ALTER` for restores? schema changes for migrations?). Run `check-db` or open the Backup page.
2. Remote SQL access from an administrator's computer (needed for `create-admin`, `transfer-sqlite`, `migrate`; the
   alternatives are `create-admin-script` and `PantryGo-schema.sql`).
3. In-process hosting of a self-contained .NET 10 app on the host's IIS (ASP.NET Core Module V2 version), WebSockets,
   write permission on `App_Data`, and app-pool settings (one worker process).
4. Host-level database backup and restore (`.bak` download/upload, retention): not used or claimed by the app.
5. A logical restore on the host (permissions, duration, maintenance mode on the host's IIS).
6. Whether a Data Protection certificate (PFX) can be loaded on the host (optional; not configured by default).
7. **The cause of the existing trial deployment's HTTP 500 is unknown**: its logs have not been read. Plausible causes
   and how this version avoids them are listed in [DEPLOY-MYASPNET.md §8](DEPLOY-MYASPNET.md#8-when-the-site-returns-an-error).

**Risks**

- Restores and transfers need `ALTER` on the tables. If the host's database user lacks it, in-app restore is refused
  (with a clear message) and recovery depends on the host's database restore.
- `appsettings.Secrets.json` is plain text on the host's disk; protection relies on the host's file isolation and IIS
  request filtering. Use a database user limited to this database.
- Data Protection keys are stored unencrypted in the database unless a certificate is configured: database read access
  allows forging sign-in cookies (the database also holds the password hashes, so the trust boundary is the same).
- Logical backups held in `App_Data/backups` are lost if the site folder is lost; keep downloaded copies off the server.
- Logical backups without snapshot isolation briefly block writes while they read (seconds at this data size).
- The SQLite reader (`Microsoft.Data.Sqlite`) is still shipped, only to read old backups.

**Deployment and migration documents:** [DEPLOY-MYASPNET.md](DEPLOY-MYASPNET.md), [DATA-MIGRATION.md](DATA-MIGRATION.md),
[TESTING.md](TESTING.md); backup and recovery in [OPERATIONS.md §4–5](OPERATIONS.md#4-backups).

## 1. What works (verified)

Each line was checked by automated tests (T), the HTTP smoke run (S) or the headless-browser run (B). See §2.

**Customer ordering (anonymous, via QR code)**
- `/Order/Order-Now?d=…` accepts the legacy QR format unchanged (base64url query string, 9 parameters). Only `RoomID` is trusted, and the building, floor, pantry, room and type are re-read from the database, so tampered names are ignored. (T, S)
- Menu with category filter chips, descriptions and images. An item appears only if it is active, its category is active, and its modifier groups are active. Groups are ordered by display order. (T, B)
- Modifier rules: required versus optional groups, single versus multiple choice, and the source's **Sweetener / Sweetener Level / "No Sugar" ⇒ "None"** rule. These are enforced in the browser **and** on the server. (T, B)
- Cart in sessionStorage, per room. Identical item and modifier combinations merge, and there are +/- quantity controls. (T, B)
- Seat number: required only for rooms with "Seat number allocated", digits 1–999. (T, S)
- One transactional server-side `POST` validates everything and writes order, items and modifiers together. It is rate-limited per IP and antiforgery-protected. (T, S)
- Confirmation page at an unguessable URL with a 30-second auto-close countdown. The customer can cancel only while the order is **New**; otherwise the button is disabled. (T, S, B)

**Staff (Staff or Admin sign-in)**
- Operator dashboard `/Order/operator-dashboard?PantryID=` shows today's orders in New, In Progress and Completed/Cancelled columns. Each card offers only the valid next statuses (1→2/4, 2→3/4). It has fullscreen, a chime on new orders, **live push via SignalR** (a new order appeared within ~1 s in testing), and 30-second polling as a fallback. (T, S, B)
- Concurrent updates: if two operators change the same order, the second gets a conflict and nothing is overwritten. (T, S)
- Order list `/Orders` with filters and paging. (S)

**Administration (Admin only)**
- Create, edit and activate/deactivate for buildings, floors, pantries, rooms, seats, menu categories, items (with image upload checked by file content), modifier groups, modifiers, and item↔group links. Created/modified audit fields are kept. (T, S)
- QR codes generated on the server (no third-party service), with a printable sheet and a per-room PNG. (T, S)
- Pantry device configuration, with the dashboard URL and a new **Release** action. (S)
- Users: create with a temporary password and forced change at first sign-in, reset password, change role, disable. The last administrator is protected. (T)
- Consumption report (BRD), replacing the Power BI page: date range, pantry, include/exclude cancelled, most/least popular, never-ordered items listed as zero, CSV export with formula-injection protection. (T, S)

**Look and feel (2026-12-04)**
- Restyled after the exported Power Pages site: theme GREY colours and Arial, the white MPD logo, the green navbar and footer,
  Power Pages-style list pages, and the Order Now, Order Confirmation, Operator Dashboard and Pantry Config pages laid out as
  in their templates. It was compared side by side with the exported templates rendered locally (desktop and phone). Responsive layouts
  and local sign-in are kept, and the CSP is unchanged (fonts self-hosted). Details in [SOURCE-INVENTORY.md §6](SOURCE-INVENTORY.md#6-look-and-feel-what-was-taken-from-the-export-2026-12-04). (B)

**Data import**
- `import-dataverse` loads buildings, floors, pantries, rooms, seats, menu categories, items, photos, modifier groups,
  modifiers and item↔group links from a Configuration Migration Tool `data.zip` or per-table CSV/Excel files, keeping the
  Dataverse IDs. It has a dry run, takes an automatic verified backup, runs all-or-nothing, and never touches accounts or orders. (T)
- **Nothing was imported from the ZIP, because it contains no rows or images**, only table definitions and site files.
  See [DATA-IMPORT.md](DATA-IMPORT.md) for the exact export to send.

**Excel, branded QR images, backup and restore (2026-12-04)**
- **Excel import/export** for Room-Location and Seat-Location, admin-only: export with IDs, a blank template with an Instructions sheet and a Lists sheet of valid IDs, and drop-downs for type and Yes/No.
  Upload → preview (new / changed with old → new / unchanged, warnings, errors by Excel row) → apply in one transaction.
  The apply is refused if the data changed since the preview. Rows absent from the file are never deleted, and an unchanged export → import creates no duplicates.
  Files saved by openpyxl and LibreOffice (shared strings) were imported in the browser run. (T, B)
- **Branded QR images** per room and per seat: the ordering link with **Copy link** (checked in the browser via the clipboard), upload/replace/revert,
  type/size/dimension checks, and QR decoding (ZXing.Net) compared with the link. An unverified image is saved only after explicit acknowledgement and stays flagged.
  The image is used in list thumbnails, QR sheets, downloads and `/Qr/{id}`. The link is never changed by an upload, and *Link changed since upload* is flagged later. (T, B)
- **Backup and restore**, admin-only:
  - The ZIP holds a database copy made with the online backup API plus a manifest with SHA-256, migrations and counts.
  - A restore validates the upload first: size, entries and paths, checksum, integrity, tables, migration compatibility, foreign keys and page size.
  - It shows the counts now versus after, requires a checkbox plus typing RESTORE, and runs behind a maintenance gate (503 for other requests, drains running ones).
  - It takes a pre-restore backup, restores through the backup API, migrates older backups, and rolls back automatically on failure.
  - An offline `restore` CLI covers the guided procedure.
  - Data Protection keys are **not** included; the session effects are documented. (T, B, CLI)

**Security and operations**
- Local accounts only; **no registration page and no default account**. The first admin is created from an administrator's own computer with `create-admin` (or `create-admin-script` for the host's SQL tool), which prompts for the password without echoing it and refuses if an admin already exists. (T)
- Password policy (12+ characters, upper/lower/digit), lockout after 5 failures for 15 minutes, login rate limit, sessions invalidated on role change or disable. (T)
- Antiforgery on every POST (a smoke test caught admin forms missing it, which is now fixed and covered by a test), strict Content-Security-Policy with no inline script and no CDNs (zero CSP violations in the browser run), HSTS, nosniff, same-origin framing only (`frame-ancestors 'self'`), Referrer-Policy and Permissions-Policy. (T, B)
- SQL Server with migrations at startup (or a SQL script), logical `backup` command, Data Protection keys persisted in the database. (T)
- `dotnet list package --vulnerable --include-transitive`: **no known vulnerable packages** (2026-12-06). All Microsoft packages are 10.0.15; Microsoft.Data.SqlClient 6.1.7; Microsoft.Data.Sqlite 10.0.15 with SQLite 3.53.3 (used only to read old backups).

## 2. What was tested

| Suite | Count | What it covers |
|---|---|---|
| `QrPayloadTests` | 9 | Encoding and decoding, legacy and space-mangled payloads, size limit, `d` precedence, parameter whitelist |
| `OrderStatusRulesTests` | 12 | Every staff transition, final states, customer-cancel rule, status codes 1–4 |
| `ModifierRulesTests` | 13 | Required/optional, single/multiple, foreign/duplicate modifiers, sweetener rule (including case), ordering |
| `TimeServiceTests` | 5 | Business-time-zone "today", Qatar (UTC+3) by Windows and IANA ID, day ranges, a DST day without midnight |
| `OrderServiceTests` | 20 | Placement and snapshot, spoofed names, merging, seat validation (9 cases), all rejection paths write nothing, inactive room/pantry/category, limits, status changes and conflicts, customer cancel, today's view per pantry, token lookup |
| `ReportServiceTests` | 1 | Sums, cancelled exclusion, zero rows, sorting, date range |
| `WebTests` | 45 | Full app pipeline: anonymous order → confirmation → cancel, antiforgery on API and forms, anonymous → login/401 on every staff area and the hub, no registration, Staff allowed/denied matrix, Admin pages, status API, audit fields, image upload validation, local QR, CSV injection, lockout, forced password change, weak password, tablet account without email and unique emails, disabled user, last-admin protection |
| `ImportTests` | 16 | Synthetic CMT and Excel-style CSV exports: ID preservation, GUID/ID/name lookups, option labels and values, note and folder images, missing-ID items, idempotency and updates, rollback on any error, dry run, updating demo rows in place, file-name recognition, auto-number parsing |
| `BrandedQrInspectTests` | 2 | Exact match, same room on another host, other link, other room, unreadable image, SVG/GIF rejected, too small, oversize, truncated PNG |
| `LocationExcelTests` | 5 | Export → import unchanged (rooms and seats), update by ID + add + no deletion, every error type blocks the whole import, stale-preview refusal, non-xlsx and wrong-sheet files, template contents |
| `FeatureWebTests` | 9 | Admin-only on Excel, QR and backup endpoints (anonymous and Staff), antiforgery on the three uploads, Excel preview writes nothing then apply over HTTP, single-use staging, branded QR upload/acknowledge/verify/use in sheet/revert, seat image separate from room |
| `BackupRestoreTests` | 10 | Logical ZIP format and per-table checksums, no keys in the backup, restore over HTTP with confirmation, pre-restore backup and undo, restore into a new database keeps IDs (with gaps) and passwords and continues numbering, 17 damaged/incompatible backups rejected (not a ZIP, truncated, `../` entry, extra entry, missing manifest, missing table file, checksum, row count, newer migration, other format, unsupported version, broken relationship, required value missing, too long, duplicate key, unknown column, invalid value), size limit, injected failures at three points → transaction rolled back and a later restore works, 503 during restore, legacy SQLite backup restored into SQL Server (counts, IDs, images, Unicode, old password) and a damaged one rejected |
| `SqlPermissionTests` | 1 | A read/write-only database user: backup works, the page shows *Restore is not possible*, restore refused with the missing permission, nothing changed |
| `SqlServerTests` | 5 | Migrations and model in sync, collation, `nvarchar`, filtered unique indexes, keys table; case-insensitive and Unicode text; 12 concurrent status changes with one winner; 20 concurrent orders; exact UTC `datetime2` round trip |
| `StartupTests` | 4 | Missing, SQLite and wrong-password connection strings → 503 and `startup-error.txt` fast, password never written; healthy `/healthz` |
| `CliTests` | 9 | Real executable against SQL Server: `create-admin` policy, single-admin guard, `--additional`, hashed storage, no password in output; `create-admin-script` (no connection needed, hash only, runs once, the account signs in); `seed-demo`, `backup` (ZIP, no overwrite, server folder), `check-db`, `restore` validate and `--yes`; `transfer-sqlite` from `.db` and ZIP, with and without orders, refusal on a non-empty database; `help`; missing/SQLite/wrong-password connection strings; `import-dataverse` with explicit IDs, backup first, accounts untouched, numbering continues |

Command: `dotnet test` with `PANTRYGO_TEST_SQLSERVER` set gives **166 passed, 0 failed, 0 skipped** (about 2 minutes, SQL
Server 2022). Service and HTTP tests run on real SQL Server databases built from the migrations (one per test class or
test, dropped afterwards), not an in-memory fake. Until 2026-12-04 the same suites ran on SQLite (148 tests).

The manual and scripted runs (scripts were kept outside the repository) were:
- An HTTP smoke run of about 80 checks against the running app.
- A headless-Chromium run: phone-sized customer ordering through the UI with the sweetener lock, push to a desktop dashboard, a status change through the UI, the confirmation state after the change, admin pages, and zero console/CSP errors.
- Screenshots reviewed for the customer menu, item sheet, confirmation, dashboard, home and admin form, and on 2026-12-04
  compared with the exported Power Pages templates rendered locally (Order Now, item popup, confirmation, dashboard, Pantry Config, list page, phone menu).

On 2026-12-04 a headless-Chromium run of the new features against a scratch database covered:
- copy link;
- branded upload → Verified badge → QR sheet → revert;
- Excel export and template download, unchanged preview, and an error preview and apply of files saved by openpyxl and LibreOffice;
- backup download → upload → confirm → restore → site working, and a damaged ZIP rejected;
- zero console errors.

The CLI `backup --out x.zip` and `restore` (validate-only, `--yes`, damaged file) were also run.

**Not tested:** myASP.NET or any Windows Server/IIS hosting (the `win-x64` publish output was produced and inspected only); SQL Server versions other than 2022 and Azure SQL; browsers other
than Chromium, including real iOS Safari and Android devices; screen readers and a formal accessibility audit; load or
soak testing; real Dataverse data (none was available, so the importer is tested with synthetic exports only); time zones other than those in the unit tests.

## 3. Deliberate differences from the Power Pages version

These follow the approved scope or fix defects found in the source. All are described in
[SOURCE-INVENTORY.md](SOURCE-INVENTORY.md).

1. **Sign-in:** local accounts with Staff and Admin roles replace Entra ID with open registration. The dashboard, order list and all admin pages now require sign-in. In the source, the Anonymous role had full create/read/update/delete on every table and the page rules were inactive.
2. **Confirmation URL** uses a random token instead of `?OrderID=<n>`, which let anyone read any order. Old `?OrderID=` links show a "no longer available" page.
3. **Ordering needs a valid, active room.** The source accepted orders with no or unknown location.
4. **Server-side validation in one transaction.** The source made three unvalidated client-side writes.
5. **Modifier settings are honored.** `IsRequired`, `SelectionType`, inactive groups and group display order are respected. The source treated every group as a required single choice.
6. **Real-time dashboard** via SignalR, which the BRD requires, with the original polling kept as a fallback.
7. **Pantry Config** is Admin-only and has a **Release** action.
8. **QR codes are generated on this server.** The source sent every room URL to api.qrserver.com. The `?d=` format is unchanged.
9. **Power BI home page** (not in the export) is replaced by a native consumption report and a staff home page with today's counts and top items.
10. **The Confirmation status-label bug** (completed orders shown as "Unknown") is fixed. Location-type labels follow the schema option set.
11. **UI:** follows the Power Pages look (2026-12-04). It keeps a few additions: category chips (only with more than one category), item descriptions, a quantity stepper, the customer's location line, and a live indicator and Home button on the dashboard.

## 4. Gaps and open items

1. **The real data has not been imported, because it is not in the ZIP.** The import command is built and tested on synthetic data. It needs the Dataverse export described in [DATA-IMPORT.md](DATA-IMPORT.md). Once received: dry run, import, then compare counts and spot-check rooms and menus. Order history is not imported (decision pending).
2. **Printed QR codes** from the Power Pages site encode the `*.powerappsportals.com` host. **Decision: reprint** all rooms from **Admin → QR Code Sheet** once `pantry.msheireb.com` is live, so the old codes stop working at cut-over.
3. **Power BI report** is not in the export, so its exact content could not be reproduced. The native report covers the BRD's consumption requirement. Any other Power BI visuals need specifying.
4. **Hosting is unverified** (see [DEPLOY-MYASPNET.md](DEPLOY-MYASPNET.md) and §0). IIS, WebSockets and file permissions paths run only on Windows.
5. **Single-process design:** one IIS worker process, because in-memory SignalR groups, rate limits and the restore maintenance mode run in one process. This is fine for a building-scale pantry service. Scaling out needs a SignalR backplane.
6. **No email or notifications.** Password resets are done by an administrator. No inventory or stock (out of scope and absent from the source).
7. **Order data retention:** orders are kept indefinitely. Decide on a retention period if required.
8. **New features: limits.**
   - **Backups:** the online restore relies on the single worker process and on `ALTER` permission; full `.bak` backups are left to the host.
   - **Branded QR images:** verification needs the QR code to be machine-readable. Heavily stylised designs may read as *Not verified*, and such images need a phone test.
   - **Excel:** formulas are read as their cached values (Excel saves them), and only `.xlsx` is accepted (not `.xls`/`.csv`).
   - **Backup ZIP:** it holds password hashes and is not encrypted, so store it securely.
   - **Pre-restore copies:** they accumulate in `backups\` until removed (no automatic retention on shared hosting).
9. **Security of the current production site (observation only, nothing changed):** per the export, anonymous users can read and modify all PantryGo tables through the Power Pages Web API, CORS is `*`, and Web API antiforgery is disabled. This should be reviewed independently of this project.

## 5. Information needed before deployment

Decisions received on 2026-12-03 are applied in the code and documents.

| # | Item | Status |
|---|---|---|
| 1 | Public host name | **Decided:** `pantry.msheireb.com`, set as `PublicBaseUrl` in [`deploy/appsettings.Production.json`](../deploy/appsettings.Production.json). TLS certificate for it still to be provided. |
| 2 | Business time zone | **Decided:** UTC+3, i.e. `Arab Standard Time` (Qatar, no daylight saving). Covered by a test. |
| 3 | Old QR codes | **Decided: reprint** all rooms from **Admin → QR Code Sheet** after go-live. No change to the Power Pages site is needed. |
| 4 | Data | **Decided:** migrate from a Dataverse data export. The importer is ready. **The export itself is still needed:** see [DATA-IMPORT.md](DATA-IMPORT.md). Open question: include order history, or start with an empty order log? |
| 5 | Accounts | **Decided:** Admins `dinup`, `sami`, `hanees`, `rijil` and a shared `admin`, plus one Staff login per pantry tablet. Email is now optional, so tablet accounts need none. See [OPERATIONS.md §2](OPERATIONS.md#2-users-and-roles). |
| 6 | Backup destination, retention, monitoring | **Not decided yet.** Logical backups (download or `App_Data/backups`) plus the host's database backups until then. |
| 7 | Reverse proxy or load balancer in front of IIS | **Not decided yet.** Leave `KnownProxies` empty if IIS faces clients directly. |
| 8 | Target server | **Decided (2026-12-06):** myASP.NET .NET Pro with its SQL Server database. Still needed: the database connection details (entered by you into `appsettings.Secrets.json`, never shared here), confirmation of the items in §0 *Not verified*, and the trial site's logs. |
| 9 | User acceptance testers and devices | Still needed. |
| 10 | Order retention period / privacy requirements | Still needed. |

**What the Dataverse export should contain.** The preferred source is the Configuration Migration Tool: a `data.zip` export of
the PantryGo tables (`cr844_*`: building, floor, pantry, room, seat, menu category, menu item, modifier group, modifier,
menu item–modifier group link) **plus the notes (annotation) attached to menu items**, which hold the images. A CSV/Excel
export per table also works if it includes the auto-number ID columns and the lookup columns, with photos supplied as files.
Step-by-step instructions: [DATA-IMPORT.md](DATA-IMPORT.md).

## 6. Suggested path to go-live

1. Deploy to a **new** site and database on myASP.NET ([DEPLOY-MYASPNET.md](DEPLOY-MYASPNET.md)), leaving the trial site untouched, and run its acceptance checklist (§9), including a restore on the host.
2. Run `import-dataverse` (dry run first) on the Dataverse export, then compare counts and spot-check rooms and menus.
3. Hold user acceptance testing with pantry staff on the real tablets and customers on real phones.
4. Take a backup and test a restore ([OPERATIONS.md](OPERATIONS.md)).
5. Cut over: reprint and replace the QR codes, and keep the Power Pages site read-only for a fallback period.
