# Moving data from the SQLite version to SQL Server

The earlier PantryGo version stored everything in one SQLite file (`pantrygo.db`). This version uses SQL Server. The
`transfer-sqlite` command copies the data from the old file (or from a backup ZIP made by the old version) into a SQL
Server database. Run it **on your own computer**; nothing has to run on the web server.

What is transferred, with every record ID unchanged:

| Data | Notes |
|---|---|
| User accounts, password hashes, roles, lockout state, security stamps | Users sign in with their existing passwords. |
| Buildings, floors, pantries, rooms, seats | IDs are kept, so printed QR codes (which contain room IDs) keep working. |
| Menu categories, items, modifier groups, modifiers, links | |
| Menu item images and branded QR images | Stored in the database as before (`varbinary`). |
| Orders, order items, order item modifiers | Only with `--include-orders`. |

Not transferred: the old Data Protection keys (`App_Data/keys`). Everybody signs in once more after the move; no data
is lost. Nothing in the old file is changed: the command reads a private copy.

## Safety rules built into the command

- It writes **only into an empty database**. If any table other than the roles already has rows, it stops and changes
  nothing. To replace existing data, use `restore` (which saves a pre-restore backup first).
- Without `--yes` it only validates and shows the row counts it would write.
- Validation before writing: the source is a PantryGo database with a known migration history; SQLite
  `integrity_check`; every value converts to its SQL Server column type; required values, maximum lengths, duplicate
  keys and every relationship are checked. Any error stops the transfer.
- The write is **one SQL Server transaction**: on any failure everything is rolled back.
- After writing, the row count of every table is compared with the source.
- New records created afterwards continue numbering after the highest transferred ID.

The database user needs `ALTER` on the tables (`db_owner`, as normally given for a hosting database) because keeping
IDs uses `SET IDENTITY_INSERT`. `check-db` tells you whether this is allowed.

## Steps

1. **Freeze the old site.** Stop it, or tell users not to change anything, so no orders are lost after the copy.
2. **Get the data:** either the `pantrygo.db` file (with the old site stopped, so its `-wal` file is merged), or a
   backup ZIP downloaded from the old site's **Admin → Backup & Restore** page. The ZIP is the safer choice while the
   old site is running.
3. **Point the commands at the new database** (an empty database that you created; section 2 of
   [DEPLOY-MYASPNET.md](DEPLOY-MYASPNET.md)). Put the connection string in `src/PantryGo.Web/appsettings.Secrets.json`
   (git-ignored), or in an environment variable for the current shell only:
   ```powershell
   $env:ConnectionStrings__PantryGo = Read-Host 'Connection string'
   ```
4. Create the schema and roles, and check the permissions:
   ```bash
   dotnet run --project src/PantryGo.Web -c Release -- migrate
   dotnet run --project src/PantryGo.Web -c Release -- check-db
   ```
   `check-db` must show "In-app restore and transfer-sqlite (keep IDs): allowed".
5. Validate (changes nothing):
   ```bash
   dotnet run --project src/PantryGo.Web -c Release -- transfer-sqlite --source path/to/pantrygo-backup.zip --include-orders
   ```
   Read the counts and any notes (for example a warning if the source has no administrator).
6. Transfer:
   ```bash
   dotnet run --project src/PantryGo.Web -c Release -- transfer-sqlite --source path/to/pantrygo-backup.zip --include-orders --yes
   ```
   The last lines must read "Transfer complete…" and "Verified: row counts in SQL Server match the source for every table."
7. Start the new site and sign in with an existing administrator account. Download a backup from the new site at once.

Leave out `--include-orders` to start with an empty order history. Orders can be added later only by a full `restore`.

## If remote SQL access is not available

`transfer-sqlite` needs a connection to the hosted database. Without remote access:

1. Start the new site once with an empty database (it creates the tables and roles).
2. Create an administrator with `create-admin-script` (see [DEPLOY-MYASPNET.md](DEPLOY-MYASPNET.md#6-data-and-the-first-administrator)).
3. Sign in, open **Admin → Backup & Restore**, upload the **old version's backup ZIP** and confirm the restore. The
   site converts it to SQL Server with the same validation, in one transaction, after saving a pre-restore backup.
   This replaces everything, including the administrator you just created: afterwards sign in with an account from
   the old data. The upload limit is `PantryGo:MaxBackupUploadMegabytes` (default 256 MB).

## Tested

- A real backup ZIP made by the previous SQLite version (commit `b78d2a9`, demo data, one administrator, four orders
  placed through the ordering API, a menu image and a branded QR image; fixture
  `tests/PantryGo.Tests/Fixtures/legacy-sqlite-backup.zip`) was transferred from the `.db` file and from the ZIP, with
  and without orders, and restored through the web restore. Checked: row counts, kept IDs, image bytes, Unicode
  (Arabic) names, case-insensitive search, sign-in with the old password, refusal on a non-empty database.
- Manually: the same data transferred into a SQL Server 2022 database, then the published site ran on it in a browser:
  ordering, live dashboard over WebSockets, admin pages, backup download, a new order numbered after the transferred ones.

Not yet tested: a transfer into the hosted database on myASP.NET.
