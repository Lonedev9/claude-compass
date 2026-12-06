# PantryGo: operations guide

This guide covers the first administrator, user management, backups and restore.
For installation, see [DEPLOY-MYASPNET.md](DEPLOY-MYASPNET.md) (shared hosting) or [DEPLOY-IIS.md](DEPLOY-IIS.md) (own server).

The commands in this guide run **on your own computer** (`dotnet run --project src/PantryGo.Web -c Release -- <command>`)
or from a published folder (`PantryGo.Web.exe <command>`), with the connection string of the target database in
`appsettings.Secrets.json` or `ConnectionStrings__PantryGo`. Each command first prints
`Database: SQL Server '<server>', database '<name>', user <user>`. **Check that it is the intended database before you
continue.** No command has to run on the web server.

## 1. First administrator (secure setup)

PantryGo ships with **no accounts, no default password, and no public registration or setup page**. Create the first
administrator in one of these ways:

- **Transferred accounts.** If you moved the data from the SQLite version ([DATA-MIGRATION.md](DATA-MIGRATION.md)), the
  existing administrators keep their passwords. Nothing else is needed.
- **`create-admin`**, when your computer can reach the database:
  ```bash
  dotnet run --project src/PantryGo.Web -c Release -- create-admin --username sami --display-name "Sami"
  ```
- **`create-admin-script`**, when the database cannot be reached from your computer (shared hosting without remote SQL
  access). It needs no connection and writes a one-time T-SQL script with the password **hash**:
  ```bash
  dotnet run --project src/PantryGo.Web -c Release -- create-admin-script --username sami --out admin.sql
  ```
  Run `admin.sql` once in the host's SQL tool after the site has started at least once, then delete the file. The
  script stops without changing anything if an administrator or a user with that name already exists.

For both commands:

- You are prompted for the password twice, and it is not echoed. Policy: at least 12 characters, with at least one upper-case letter, one lower-case letter and one digit.
- They refuse if an administrator already exists. Add further administrators from the web UI (**Admin → Users**). In an emergency, run again with `--additional`.
- Scripted use only: `--password-stdin` reads the password from the first line of standard input. Do not put passwords on the command line or in scripts that are saved to disk.
- The password is stored only as an ASP.NET Core Identity hash (PBKDF2). It is never printed or logged.

If the site starts with no administrator, it writes a warning to its log as a reminder.

## 2. Users and roles

| Role | Can do |
|---|---|
| **Staff** | Operator dashboard (any pantry), change order status, order list. |
| **Admin** | Everything Staff can do, plus master data (buildings, floors, pantries, rooms, seats), menu (categories, items, images, modifier groups, modifiers, links), QR codes, pantry device configuration, users, and the consumption report. |
| Customers | No account. They can only reach the ordering page for an active room, through its QR code, and their own confirmation page. |

Under **Admin → Users**:
- **New user:** set a role and a *temporary* password, then give it to the person by a separate channel. At first sign-in they must choose their own password before they can do anything else.
- **Reset password:** sets a new temporary password and again forces a change at next sign-in.
- **Disable:** locks the account indefinitely and signs it out within 5 minutes. Disabled accounts are kept, so the order history still shows who changed what.
- You cannot demote or disable the last active administrator, or remove your own Admin role.

Security behavior:
- An account locks for 15 minutes after 5 failed sign-ins. The sign-in page is also rate-limited per IP address.
- A staff session lasts 12 hours (sliding). With "Keep me signed in", the cookie survives a browser restart.

**Agreed accounts (decided 2026-12-03).** Email is optional for every account. When an email is given, it must be unique.

| User name | Role | Who | How it is created |
|---|---|---|---|
| `sami` (or whichever of the four goes first) | Admin | Sami | `create-admin` on the server (§1) |
| `dinup`, `hanees`, `rijil` | Admin | Dinup, Hanees, Rijil | **Admin → Users → New user** by the first administrator, each with a temporary password |
| `admin` | Admin | Shared administrator login | Same as above. A shared account's changes appear in audit fields as "admin", not as a person. Give it a long password held by a named owner, and prefer the personal accounts for day-to-day work. |
| `pantry-<name>`, e.g. `pantry-3n` | Staff | One per pantry tablet | Same as above, with no email. On the tablet, sign in, tick **Keep me signed in**, and open the dashboard URL from **Admin → Pantry Config**. |

A pantry account can see and update every pantry's dashboard, as in the source, where any device could open any `PantryID`.
Disable a single pantry account if its tablet is lost.

Passwords are chosen at creation time and are never stored in these documents or the repository.

## 3. Day-to-day administration

- **Locations:** a room needs an active floor, an active building and an active pantry before customers can order from it. Deactivating a room or pantry stops new orders from it immediately.
- **QR codes and ordering links:** each room and seat has a **QR & link** page (**Master → Room-Location / Seat-Location → QR & link**).
  It shows the exact ordering link with a **Copy link** button, the QR code currently in use, and download and print buttons.
  **Admin → QR Code Sheet** prints every active room; **Seat-Location → QR sheet** prints every active seat.
  The link is `https://<host>/Order/Order-Now?d=…`, in the same format as the Power Pages site. `d` carries the room ID plus the building, floor,
  room and pantry names and the location type. Only the room ID is used when an order is placed, so a code printed before a rename keeps
  working. A seat's link is its room's link; the customer types the seat number.
  **Set `PantryGo:PublicBaseUrl` before giving links to Marketing or printing**, or the links will point to whatever host name you used to open the page.
  Codes printed by the Power Pages site carry the Power Pages host name. They work with this app only through a redirect from that site and with the room IDs preserved. Otherwise reprint them (see the final report).
- **Branded QR images:** Marketing creates a branded QR image from the copied link outside the app. On the location's **QR & link** page,
  upload it as a PNG or JPEG (at most 2 MB, 64–6000 px). The app decodes the QR code in the image and compares it with the link:
  - **Verified**: the image contains exactly this link. It is saved.
  - **Not an exact match / mismatch / unreadable**: the image opens another host or older names, a different link (for example a short link), or no QR code could be read.
    It is **not** saved unless you tick *Save even though it is not verified*, after testing the image with a phone. Saved images keep a "Not verified" badge.
  The uploaded image replaces the generated code everywhere that location's code is shown, printed or downloaded (list thumbnails, QR sheets,
  the **Download** buttons and `/Admin/{Rooms|Seats}/Qr/{id}`). **Revert to generated QR** removes it. Uploading never changes the link.
  If the host name or a room, floor, building or pantry name changes later, the link changes and the page shows **Link changed since upload**:
  ask Marketing for a new image. The old image still opens the right room as long as its host name still reaches this site.
  Images are stored in the database, so they are included in backups.
- **Excel import / export (rooms and seats):** **Room-Location** or **Seat-Location → 📊 Excel import / export**.
  - **Export current records** downloads all rows with their IDs. **Blank template** downloads the same columns with no rows. Both include an *Instructions* sheet and a *Lists* sheet with the valid floor, pantry and room IDs.
  - Edit the workbook and upload it. You will see a preview: new, changed (old → new for each field) and unchanged rows, warnings, and every error with its Excel row number.
  - **Apply import** writes all changes in one transaction. If any row has an error, nothing is saved. Rows missing from the file are **never deleted**; set *Active* to *No* to retire a location.
  - A row with an ID updates that record, and a row without an ID is added. A non-existent or duplicated ID is an error. Floor, pantry and room are matched by ID; if the ID cell is blank, they are matched by exact name.
  - If someone changes rooms or seats between preview and apply, the import is refused and a fresh preview is shown. Uploaded files are kept in `<DataDirectory>\staging` for at most 2 hours.
  - Renaming a room or moving it changes its link (see above). The preview warns when this affects rooms with a branded image.
- **Menu:** an item appears on the customer menu only when it is active, its category is active, and every modifier group it uses is active. Use the item's edit page to link modifier groups and set their display order. Groups marked *Required* must be answered. *Single* groups allow one choice.
- **Sweetener rule (from the source):** when an item has groups named "Sweetener" and "Sweetener Level", choosing "No Sugar" forces the level to "None", and "None" is only allowed with "No Sugar". Names are matched without regard to case.
- **Pantry device configuration** (**Admin → Pantry Config**): marks a pantry as paired with a tablet and shows the dashboard URL to open on it. **Release** frees a pantry so it can be paired with a different tablet.

## 4. Backups

All application data is in the SQL Server database: users and password hashes, locations, the menu and menu images,
branded QR images, orders, settings, and the Data Protection keys. There are no uploaded files on disk.

Use **two independent kinds of backup**:

| Kind | Made by | Contains | Restored by |
|---|---|---|---|
| **Logical backup** (ZIP) | PantryGo: browser download, server copy, or `backup` command | Every PantryGo table as JSON, with IDs, plus `manifest.json` (row counts, SHA-256 per table, migrations, version). **No** Data Protection keys, no schema. | PantryGo's restore (browser or `restore` command), into a database of the same or a newer PantryGo version. |
| **Full database backup** (`.bak`) | The hosting control panel, or SQL Server on your own server | The whole database, including schema and keys | The hosting control panel / SQL Server |

PantryGo does **not** make or restore `.bak` files. On shared hosting, `BACKUP DATABASE` writes the file on the SQL
Server machine, where the site cannot read it, so the app does not offer it. Whether the host's control panel can
create, download, upload and restore `.bak` files, and how long it keeps them, must be checked on the host (it has not
been verified). **Admin → Backup & Restore** shows whether the database user has the `BACKUP DATABASE` permission, for
information only.

### Logical backup from the browser

**Admin → Backup & Restore → Download backup** downloads `pantrygo-backup-<UTC timestamp>.zip`:

| Entry | Content |
|---|---|
| `manifest.json` | format `pantrygo-backup` version 2, app version, time and user, migrations, row counts, one SHA-256 per table file |
| `data/<Table>.json` | `{ "table", "columns", "rows" }`: one file per PantryGo table, binary values (images) as base64, times in UTC |

All tables are read in **one transaction** (SNAPSHOT isolation if the database allows it, otherwise SERIALIZABLE, which
briefly holds back writes), so the backup is consistent while the site is in use. Reading needs only `SELECT`.

The ZIP contains password hashes and personal data: store it like any confidential backup.

### From the command line (your computer)

```bash
dotnet run --project src/PantryGo.Web -c Release -- backup --out D:/Backups/pantrygo-2026-12-06.zip   # never overwrites
dotnet run --project src/PantryGo.Web -c Release -- backup                                          # into the data folder's backups/
```

A non-zero exit code means the backup failed. A scheduled backup can run on any computer that can reach the database
(Windows Task Scheduler, cron). On shared hosting without remote SQL access, download backups from the browser and rely
on the host's database backups.

**Recommended:** a logical backup at least daily and before every change (import, restore, upgrade), kept off the
server (14 daily and 12 monthly copies), **plus** the host's own database backups.

### Authentication keys and sessions

The Data Protection keys (sign-in cookies and form tokens) are stored in the database table `DataProtectionKeys` by
default. A **full** database backup includes them; a **logical** backup does not, and a logical restore never replaces
them.

| Situation | Effect on sessions |
|---|---|
| Logical restore into the same database | Users stay signed in. A user who does not exist in the backup, or whose password or security stamp differs there, is signed out within 5 minutes (the security-stamp check). |
| Logical restore into a new database, or a move from the SQLite version | Everyone is signed out once, and pages open in a browser must be reloaded before a form can be submitted. No data is lost. |
| Full database restore (`.bak`) | Keys come back with the database: sessions issued after that backup are signed out. |

## 5. Restore

### From the browser

1. **Admin → Backup & Restore → Restore from a backup**, choose a ZIP downloaded from PantryGo (this version or the
   earlier SQLite version) and click **Check backup**. The live database is not touched yet. The upload is checked for:
   - size: at most `PantryGo:MaxBackupUploadMegabytes` (default 256 MB), and the content at most 8× that;
   - ZIP structure: only `manifest.json` and `data/<Table>.json` (or `pantrygo.db` for the SQLite version), no folders or `..`;
   - the SHA-256 of every table file (SQLite version: of the database file, plus `PRAGMA integrity_check`);
   - format and migration history: a backup from a **newer** version is refused; an older one is accepted;
   - every row: column names, types, required values, maximum lengths, duplicate keys, and every relationship between tables;
   - the database user's permissions (`SELECT`, `INSERT`, `DELETE`, and `ALTER` to keep the IDs).
2. The confirmation page shows the backup's date, author and version, and compares the row counts now and after the
   restore. Tick the box and type **RESTORE** to confirm. **Cancel** deletes the staged file.
3. During the restore:
   1. The site enters maintenance mode: other requests get *503 "being restored"*; requests already running may finish (up to 30 s).
   2. A logical backup of the current data is saved as `backups/pre-restore-<timestamp>.zip`. If that fails, the restore does not start.
   3. In **one SQL Server transaction**, all PantryGo tables are emptied and refilled from the backup with the original
      IDs (`SqlBulkCopy` with identity values kept, constraints checked). New records continue after the highest restored ID.
   4. Maintenance mode ends. This usually takes a few seconds.
4. **If any step fails**, the transaction is rolled back by SQL Server: the data is exactly as before, and the page says so.
5. **To undo a restore**, use **Backups on the server → Restore…** on the `pre-restore-…` file.

If **Restore is not possible on this server** appears, the database user lacks `ALTER` (or another listed permission),
or the data folder is not writable. Restore needs `db_owner` (or `db_ddladmin` plus read/write). Ask the host for the
permission, or use the host's database restore. The page still validates backups.

The restore assumes a **single worker process** (no web garden), because maintenance mode is per process.

### From the command line (your computer)

```bash
dotnet run --project src/PantryGo.Web -c Release -- restore --file path/to/pantrygo-backup.zip          # validate only
dotnet run --project src/PantryGo.Web -c Release -- restore --file path/to/pantrygo-backup.zip --yes    # restore
```

Same checks, pre-restore backup and single transaction as the browser. The site may keep running, but requests made
by the site during the restore may wait for it or see partial results only after it commits; restore at a quiet time.

### Recovery paths

| Problem | Recovery |
|---|---|
| Wrong data entered, bad import | Logical restore of the last good backup, or the automatic `pre-restore-…` / `pantrygo-…` backup made before the import. |
| Database lost or damaged | Host's database restore (`.bak`); or create an empty database, start the site (schema), then a logical restore. |
| Site folder lost | Redeploy the package and `appsettings.Secrets.json`. `App_Data/backups` is lost with it, so keep backups off the server. |
| Connection string / password lost | Reset the database user's password in the control panel and update `appsettings.Secrets.json`. |
| Data Protection keys lost | Everyone signs in again; no data is lost. |

**Test a restore on the target host before go-live** (see the checklist in [DEPLOY-MYASPNET.md §9](DEPLOY-MYASPNET.md#9-acceptance-checklist-on-the-host-before-calling-it-production-ready)).

## 6. Upgrades

1. Download a logical backup, and make a host-level database backup.
2. Publish the new version over the site folder, without deleting extra files (`App_Data`, `appsettings.Secrets.json`).
3. Recycle the site. Pending migrations are applied at startup. If `PantryGo:AutoMigrate` is `false`, run `migrate` from
   your computer or `deploy/sql/PantryGo-schema.sql` in the host's SQL tool first.

## 7. Logs

If the database cannot be reached or prepared at startup, the site answers **503** and writes the reason (never the
password) to `<DataDirectory>/logs/startup-error.txt`; `/healthz` answers `ok` or `unavailable`.

On Windows, ASP.NET Core writes **warnings and errors** to the Windows Event Log (Application log) by default (on shared
hosting this log is usually not visible to you):
lockouts, failed status updates, unhandled errors, and the "no administrator" reminder. Startup failures
of the hosting module appear there under the source "IIS AspNetCore Module V2".

For troubleshooting, temporarily set `stdoutLogEnabled="true"` in `web.config` and create the `logs` folder, which the app-pool
identity must be able to write to. That captures all console logging, including Information-level entries
for orders placed, status changes and sign-ins. Turn it off again afterwards, because the file is not rotated.
