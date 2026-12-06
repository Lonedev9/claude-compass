# Importing the existing data from Dataverse

## Why an extra export is needed

The Power Pages ZIP (`PantryGo_PowerPagesSolution_1_0_0_1.zip`) is a **solution** export. It contains the 13
table definitions, the site's pages, templates, CSS and images, but **no table rows**. In particular, there
are no buildings, rooms, menu categories, drinks, modifier groups, modifiers or menu-item photos in it.
Running the importer on it reports exactly that:

```
source: PantryGo_PowerPagesSolution_1_0_0_1.zip: no data.xml inside, skipped (is it a solution export? Solutions contain no rows).
The export contains no PantryGo master-data or menu rows. Nothing to import.
```

The menu shown in the screenshots of the new app ("Karak Tea", "Americano", …) is the **sample** data from
`seed-demo`. It is not the real menu, and it is never written to production by the importer.

## What to export (preferred: Configuration Migration Tool)

Use the Configuration Migration Tool (`pac tool cmt`, or *DataMigrationUtility.exe* from the
`Microsoft.CrmSdk.XrmTooling.ConfigurationMigration.Wpf` package) against the environment that hosts the
PantryGo site:

1. **Create schema**: select the solution that contains PantryGo and add these tables with **all fields**:

   | Table (logical name) | Needed for |
   |---|---|
   | `cr844_building` | Buildings |
   | `cr844_floor` | Floors |
   | `cr844_pantry` | Pantries |
   | `cr844_room` | Rooms / locations (their `Room_Id` is in every QR code) |
   | `cr844_seat` | Seats |
   | `cr844_menucategory` | Menu categories |
   | `cr844_menuitem` | Drinks / items |
   | `cr844_modifiergroup` | Modifier groups (Sugar, Milk, …) |
   | `cr844_modifier` | Modifiers (No Sugar, Oat, …) |
   | `cr844_menuitemmodifiergroup` | Which groups each item offers, in which order |
   | `annotation` (**Note**) | **Menu photos.** The Order Now page loads each item's picture from the note attached to it. Include the fields `objectid`, `documentbody`, `filename`, `mimetype`, `isdocument`, `modifiedon`. A filter of *Regarding = Menu Item* keeps the file small. |

   Order tables (`cr844_ordermaster`, `cr844_orderitemdetail`, `cr844_orderitemmodifier`) are optional. The importer
   reports them but does **not** import order history yet (open decision, see the final report).
2. **Export data** with that schema. The result is a `data.zip` holding `data.xml`, `data_schema.xml` and
   `[Content_Types].xml`.
3. Send the `data.zip`. Treat it as internal data: it contains the building layout.

## Alternative: per-table Excel or CSV files

From make.powerapps.com → **Tables** → each table above → **Export → Export data**, or **Export to Excel**
from a view that shows *all* columns:

- One file per table, `.csv` or `.xlsx`. The file name must contain the table name, such as `cr844_menuitem.csv`,
  `Menu Items.xlsx` or `Active Menu Item Modifier Groups 04-12-2026.xlsx`.
- Columns may use logical names (`cr844_menuitem_id`) or display names (`MenuItem_Id`).
- **Include the ID columns** (`Building_Id`, `Floor_Id`, `Pantry_Id`, `Room_Id`, `Seat_Id`, `MenuCategory_Id`,
  `MenuItem_Id`, `ModifierGroup_Id`, `Modifier_Id`, `MenuGroup Id`) and the lookup columns. Where the parent's
  `…_Id` column is present, it is used. Otherwise the lookup's name must be unique.
- Excel/CSV exports **do not contain the photos**. Either also send the notes through the
  Configuration Migration Tool, or put the image files in a folder named `<MenuItem_Id>.<ext>` (`0012.jpg`), or
  exactly after the item name (`Karak Tea.png`), and pass `--images <folder>`.

## Running the import

From your own computer, with the target database's connection string in `appsettings.Secrets.json` or
`ConnectionStrings__PantryGo` (see [DEPLOY-MYASPNET.md](DEPLOY-MYASPNET.md)), or from a published folder on a server you administer.
The database user needs `ALTER` on the tables (`db_owner`), because keeping the Dataverse IDs uses `IDENTITY_INSERT`:

```powershell
# 1) Check first: reads everything, validates every row and link, writes nothing.
.\PantryGo.Web.exe import-dataverse --source D:\Import\data.zip --dry-run

# 2) Import. A logical backup ZIP is written to <DataDirectory>\backups first (on the computer running the command).
.\PantryGo.Web.exe import-dataverse --source D:\Import\data.zip

# Excel/CSV folder plus a folder of photos:
.\PantryGo.Web.exe import-dataverse --source D:\Import\tables --images D:\Import\photos
```

Locally: `dotnet run --project src/PantryGo.Web -- import-dataverse --source <path> --dry-run`.

What it does:

- **Keeps the Dataverse IDs.** `Room_Id` 42 becomes room 42, so QR codes and links stay valid. A menu item without
  a `MenuItem_Id` (the column is optional in Dataverse) gets the next free ID, with a warning.
- **Insert or update by ID.** Rows that already exist with the same ID are updated, and unchanged rows are left alone.
  Running it twice is harmless. Rows are never deleted. Audit columns show `dataverse-import`.
- **All or nothing.** It runs in one transaction. Any error (a missing parent, a duplicate ID, a bad Yes/No or option value)
  is listed and **nothing is written**.
- **Images:** JPEG, PNG, GIF or WebP, checked by content, up to `PantryGo:MaxImageBytes`. When an item has several notes,
  the newest one wins.
- **Never touches** user accounts, roles, passwords, Data Protection keys or orders.

Then sign in and check **Master** and **Menu**, open a room's QR code page and place a test order.

**Recommended order for go-live:** run it on a fresh database (no `seed-demo`), create the administrators, and import.
If you import into a database that has demo data, rows whose IDs collide are overwritten, and the remaining demo rows
stay. Use a fresh database for production.
