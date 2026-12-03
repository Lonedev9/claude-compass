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
- **QR codes:** **Master → Rooms / Locations → Print QR**, or **Admin → QR Code Sheet** for every active room. Codes contain the room ID only, and everything else is looked up when the code is scanned, so renaming a room does not require reprinting.
  **Set `PantryGo:PublicBaseUrl` before printing**, or the codes will point to whatever host name you used to open the page.
  Codes printed by the Power Pages site carry the Power Pages host name. They work with this app only through a redirect from that site and with the room IDs preserved. Otherwise reprint them (see the final report).
- **Menu:** an item appears on the customer menu only when it is active, its category is active, and every modifier group it uses is active. Use the item's edit page to link modifier groups and set their display order. Groups marked *Required* must be answered. *Single* groups allow one choice.
- **Sweetener rule (from the source):** when an item has groups named "Sweetener" and "Sweetener Level", choosing "No Sugar" forces the level to "None", and "None" is only allowed with "No Sugar". Names are matched without regard to case.
- **Pantry device configuration** (**Admin → Pantry Config**): marks a pantry as paired with a tablet and shows the dashboard URL to open on it. **Release** frees a pantry so it can be paired with a different tablet.

## 4. Backups

The database is a single SQLite file, `pantrygo.db`, in the data directory. Because the site runs SQLite in WAL mode,
**do not copy the `.db` file while the site is running**: the copy can be inconsistent.

Use the built-in online backup. It is safe while the site is running:

```powershell
.\PantryGo.Web.exe backup
# -> <DataDirectory>\backups\pantrygo-20261203-020000.db (integrity_check: ok)
.\PantryGo.Web.exe backup --out \\backupserver\pantrygo\pantrygo-$(Get-Date -Format yyyyMMdd-HHmm).db
```

A non-zero exit code means the backup or its integrity check failed.

**Recommended schedule:** a nightly Windows Task Scheduler job running `backup`, then copy the file off the server
(your normal file-backup system can pick up `backups\`). Keep at least 14 daily and 12 monthly copies,
and delete old local copies, for example with `Get-ChildItem backups\*.db | Where LastWriteTime -lt (Get-Date).AddDays(-14) | Remove-Item`.

Example scheduled task, run as an account with access to the data folder:

```powershell
$action  = New-ScheduledTaskAction -Execute 'D:\Sites\PantryGo\PantryGo.Web.exe' -Argument 'backup' -WorkingDirectory 'D:\Sites\PantryGo'
$trigger = New-ScheduledTaskTrigger -Daily -At 2:00am
Register-ScheduledTask -TaskName 'PantryGo backup' -Action $action -Trigger $trigger -User 'DOMAIN\svc-pantrygo' -Password (Read-Host 'Service account password')
```

Also back up the **`keys\` folder** in the data directory. These are the ASP.NET Core Data Protection keys. Losing them
signs everyone out and invalidates open forms, but loses no data. On Windows they are encrypted with DPAPI for
the app-pool identity, so they can only be used on the same server and account.

Test a restore at least once before go-live.

## 5. Restore

1. Stop the site: `Stop-WebAppPool PantryGo` (or stop it in IIS Manager).
2. Keep the current files in case you need them: rename `pantrygo.db`, `pantrygo.db-wal` and `pantrygo.db-shm`.
3. Copy the backup into the data directory as `pantrygo.db`. Do not restore old `-wal` or `-shm` files.
4. Optionally, check it with `PantryGo.Web.exe migrate`. This also applies any migrations needed if the backup comes from an older version.
5. Start the site: `Start-WebAppPool PantryGo`.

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
