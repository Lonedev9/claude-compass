# PantryGo: operations guide

This guide covers the first administrator, user management, backups and restore.
For installation on IIS, see [DEPLOY-IIS.md](DEPLOY-IIS.md).

In the examples, `PantryGo.Web.exe` is run from the site folder (for example `D:\Sites\PantryGo`), in an
elevated PowerShell running as an account that can write to the data folder. Each command first prints
`Database: <path>`. **Check that it is the production database before you continue.**

## 1. First administrator (secure setup)

PantryGo ships with **no accounts, no default password, and no public registration page**. The only way to
create the first administrator is to run a command on the server, which requires an interactive
logon to the server.

```powershell
cd D:\Sites\PantryGo
.\PantryGo.Web.exe create-admin --username sami --display-name "Sami"
```

- You are prompted for the password twice, and it is not echoed. Policy: at least 12 characters, with at least one upper-case letter, one lower-case letter and one digit.
- The command refuses to run if an administrator already exists. Add further administrators from the web UI (**Admin → Users**). In an emergency, run it again with `--additional`.
- Scripted use only: `--password-stdin` reads the password from the first line of standard input. Do not put passwords on the command line or in scripts that are saved to disk.
- The password is stored only as an ASP.NET Core Identity hash (PBKDF2).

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

The database is a single SQLite file, `pantrygo.db`, in the data directory. It holds everything the app stores:
users and password hashes, locations, the menu and menu images, branded QR images, orders and settings.
There are no other uploaded files. Because the site runs SQLite in WAL mode,
**do not copy the `.db` file while the site is running**: the copy can be inconsistent. All the backup methods below use SQLite's
online backup API and check the copy with `PRAGMA integrity_check`.

### From the browser

**Admin → Backup & Restore → Download backup** downloads `pantrygo-backup-<UTC timestamp>.zip`. It contains:

| Entry | Content |
|---|---|
| `pantrygo.db` | consistent copy of the whole database (single file, no `-wal`/`-shm`) |
| `manifest.json` | format version, app version, creation time and user, SHA-256 of `pantrygo.db`, applied migrations, row counts |

**Not included:** the Data Protection keys (`keys\` folder) and configuration files such as `appsettings.Production.json`, which hold no
application data. Back these up separately (see below). The ZIP contains password hashes and personal data, so store it like any other confidential backup.

### From the command line

```powershell
.\PantryGo.Web.exe backup
# -> <DataDirectory>\backups\pantrygo-20261203-020000.db (integrity_check: ok)
.\PantryGo.Web.exe backup --out \\backupserver\pantrygo\pantrygo-$(Get-Date -Format yyyyMMdd-HHmm).db
.\PantryGo.Web.exe backup --out D:\Backups\pantrygo-$(Get-Date -Format yyyyMMdd-HHmm).zip   # same ZIP as the browser download
```

A non-zero exit code means the backup or its integrity check failed.

**Recommended schedule:** a nightly Windows Task Scheduler job running `backup`, then copy the file off the server
(your normal file-backup system can pick up `backups\`). Keep at least 14 daily and 12 monthly copies,
and delete old local copies, for example with `Get-ChildItem backups\*.db | Where LastWriteTime -lt (Get-Date).AddDays(-14) | Remove-Item`.
That folder also holds the automatic `pre-restore-*.db` copies; they follow the same retention.

Example scheduled task, run as an account with access to the data folder:

```powershell
$action  = New-ScheduledTaskAction -Execute 'D:\Sites\PantryGo\PantryGo.Web.exe' -Argument 'backup' -WorkingDirectory 'D:\Sites\PantryGo'
$trigger = New-ScheduledTaskTrigger -Daily -At 2:00am
Register-ScheduledTask -TaskName 'PantryGo backup' -Action $action -Trigger $trigger -User 'DOMAIN\svc-pantrygo' -Password (Read-Host 'Service account password')
```

### Authentication keys and sessions

Also back up the **`keys\` folder** in the data directory. These are the ASP.NET Core Data Protection keys, which sign the sign-in cookies
and form tokens. On Windows they are encrypted with DPAPI for the app-pool identity, so they can only be used on the same server and account.
That is why they are not in the backup ZIP.

| Situation | Effect on sessions |
|---|---|
| Restore on the same server (keys unchanged) | Users stay signed in. A user who does not exist in the backup, or whose password or security stamp differs there, is signed out within 5 minutes (the security-stamp check). |
| Restore on a new server or after losing `keys\` | Everyone is signed out once, and pages open in a browser must be reloaded before a form can be submitted. No data is lost. |

Test a restore at least once before go-live.

## 5. Restore

### From the browser (online, recommended)

1. **Admin → Backup & Restore → Restore from a backup**, choose a ZIP downloaded from PantryGo and click **Check backup**.
   The live database is not touched yet. The upload is checked for:
   - size: at most `PantryGo:MaxBackupUploadMegabytes`, default 256 MB, and the database inside at most 8× that;
   - ZIP structure: exactly `manifest.json` and `pantrygo.db`, with no folders, `..` or other entries;
   - a SHA-256 match with the manifest;
   - a SQLite header and `PRAGMA integrity_check`;
   - the PantryGo tables present;
   - migration history: a backup from a newer version is refused, and an older one is upgraded after the restore;
   - `foreign_key_check`;
   - the same page size as the live database.
2. The confirmation page shows the backup's date, author and version, and compares the row counts now and after the restore (users, locations, menu, images, orders).
   Tick the box and type **RESTORE** to confirm. **Cancel** deletes the staged file.
3. During the restore:
   1. The site enters maintenance mode: other requests get *503 "being restored"* and requests already running are allowed to finish (up to 30 s).
   2. A copy of the current database is saved as `backups\pre-restore-<timestamp>.db`.
   3. The backup is written into the live database through SQLite's backup API, as one transaction.
   4. `integrity_check` runs, then migrations, then the roles check.
   5. Maintenance mode ends. This usually takes a few seconds.
4. **If any step fails**, the pre-restore copy is written back automatically and the page says so; nothing is lost.
   If that rollback also fails, the site stays in maintenance mode (503) until it is restarted. Use the offline procedure with the `pre-restore-*.db` file named in the message.
5. **To undo a restore**, use **Backups on the server → Restore…** on the `pre-restore-…` file. That restore goes through the same checks and confirmation.

The online restore assumes the IIS app pool runs a **single worker process** (the default; do not enable web gardens),
because maintenance mode is per process.

### Offline (guided procedure)

Use this procedure if the browser restore is not possible: the site will not start, the backup is larger than the upload limit, the page sizes differ, or the site is stuck in maintenance mode.

1. Stop the site: `Stop-WebAppPool PantryGo` (or stop it in IIS Manager). Wait until `w3wp.exe` for the pool has exited.
2. Open PowerShell as an administrator in the site folder and check the backup without changing anything:
   ```powershell
   .\PantryGo.Web.exe restore --file D:\Backups\pantrygo-backup-20261204-020000.zip
   ```
   It prints the same checks and the before/after counts. Use the name of a file in `backups\` (for example `pre-restore-20261204-101500.db`) to go back to a server-side copy.
3. Restore:
   ```powershell
   .\PantryGo.Web.exe restore --file D:\Backups\pantrygo-backup-20261204-020000.zip --yes
   ```
   It saves `backups\pre-restore-<timestamp>.db`, restores, applies migrations, and rolls back on failure. A non-zero exit code means nothing was changed, or the change was rolled back.
4. Start the site: `Start-WebAppPool PantryGo`, then sign in and check **Admin → Backup & Restore** and a few pages.

As a last resort, with the site stopped, you can replace the file by hand. Rename the current `pantrygo.db`, `pantrygo.db-wal` and `pantrygo.db-shm`.
Copy the `pantrygo.db` from inside the ZIP, or a `.db` from `backups\`, into the data directory as `pantrygo.db`. Never restore old `-wal` or `-shm` files.
Run `PantryGo.Web.exe migrate`, then start the site.

## 6. Upgrades

1. Run `backup`.
2. Publish the new version over the site folder. The data directory, being outside the site folder, is untouched. The publish output never contains a database.
3. Recycle the app pool. Pending migrations are applied at startup. If you prefer to apply them by hand, set `PantryGo:AutoMigrate` to `false` and run `migrate`.

## 7. Logs

On Windows, ASP.NET Core writes **warnings and errors** to the Windows Event Log (Application log) by default:
lockouts, failed status updates, unhandled errors, and the "no administrator" reminder. Startup failures
of the hosting module appear there under the source "IIS AspNetCore Module V2".

For troubleshooting, temporarily set `stdoutLogEnabled="true"` in `web.config` and create the `logs` folder, which the app-pool
identity must be able to write to. That captures all console logging, including Information-level entries
for orders placed, status changes and sign-ins. Turn it off again afterwards, because the file is not rotated.
