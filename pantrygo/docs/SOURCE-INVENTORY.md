# PantryGo — Source Inventory and Feature Mapping

Source: `PantryGo_PowerPagesSolution_1_0_0_1.zip` (unmanaged solution, version 1.0.0.1,
publisher prefix `cr844`). 354 files, inspected directly. The BRD was used only as background.

This document records **what the export actually contains**, how each piece maps to the
ASP.NET Core replacement, and what the export does **not** contain.

## 1. Contents of the export

| Folder / file | What it is | Count |
|---|---|---|
| `customizations.xml` | Dataverse schema: 13 custom tables, choices, relationships, saved views, forms | 1 |
| `powerpagecomponents/` | Power Pages site metadata (pages, templates, forms, lists, permissions, settings) | 344 components |
| `Formulas/` | 12 calculated columns (`.xaml`) + 1 Power Fx formula column (`.yaml`) | 13 |
| `Workflows/GenerateRoomQRCode-*.json` | Power Automate cloud flow | 1 |
| `Assets/` | Site and site-language records | 2 |

Power Pages component types found (by type code): 2 publishing states, 72 web pages
(many soft-deleted), 8 web files, 2 web-link sets, 31 web links, 12 page templates,
11 content snippets, 23 web templates, 87 site settings, 5 page access rules
(3 inactive), 3 web roles, 2 website-access records, 5 site markers, 33 basic forms,
3 basic-form metadata records, 11 lists, 16 table permissions, 1 bot consumer.

### 1.1 Active pages and what implements them

| Page (URL) | Implemented by | Notes |
|---|---|---|
| `/` Home | Content: **embedded Power BI dashboard** (`{% powerbi %}`, AAD auth) | The report itself is **not** in the export |
| `/Mater/Building`, `/Floor`, `/Pantry`, `/Room`, `/Seat` | Lists + Create/Details/Edit basic forms | No Delete action on any list. Seat nav link inactive |
| `/Menu/Menu-Category`, `/Menu-Item`, `/Modifier-Group`, `/Modifier`, `/Menu-Item-Modifier-Group` | Lists + Create/Details/Edit forms | Menu-item image = attached note (annotation) |
| `/Order/Order-Now` | Web template **"Order Now Web Template" v17** (52 KB) | Customer ordering page |
| `/Order/order-confirmation` | Web template **"Order Confirmation Web Template" v2.7** | Confirmation + cancel |
| `/Order/operator-dashboard` | Web template **"Operator Dashboard Web Template" v6** | Staff tablet view; nav link inactive (reached by URL) |
| `/Order/Pantry-Config` | Web template **"Pantry Config Web Template"** | Tablet/pantry pairing; nav link inactive |
| `/Order/Order-Details` | List "Active Order Master List" + startup script | Read-only order list with an "Order Summary" column filled by JS |

Unused or deleted (not reproduced): "Menu Item List With Image" and "Image List Template"
(only referenced by deleted pages), "Ordered Items", "Order Item", "Order Item Modifier",
"Test", and the deleted copies of "Order Now" and "Order Details".

## 2. Data model (from `customizations.xml`)

Each table has a GUID primary key **and** a human-facing auto-number `*_id` (`{SEQNUM:n}`).
The templates join tables on these auto-number IDs, not on GUID lookups.

| Table | Key columns | Notes |
|---|---|---|
| Building | building (name), building_id (auto 4), isactive | |
| Floor | floor, floor_id, building (lookup), building_id (calc), isactive | |
| Pantry | pantry, pantry_id, floor (lookup), side (North/South/East/West), isactive, **isdeviceactive** | `isdeviceactive` is set by Pantry Config |
| Room | room, room_id, floor, pantry (lookups), **locationtype** (1 Desk, 2 Lobby, 3 Meeting Room, 4 Reception, 5 Office), **seatnumberallocated**, qrcode (URL text), isactive | |
| Seat | seat, seat_id, room (lookup), locationtype, qrcode, isactive | Nothing in the export populates the seat `qrcode` |
| Menu Category | menucategory, menucategory_id, isactive | Not used by the Order Now page |
| Menu Item | menuitem, menuitem_id, menucategory, description (100), menuimage (text, unused), isactive | Image comes from an attached note |
| Modifier Group | modifiergroupname, modifiergroup_id, **isrequired**, **selectiontype** (Single/Multiple), description, isactive | |
| Modifier | modifiername, modifier_id, modifiergroup (lookup), description, isactive | |
| MenuItem ModifierGroup | menugroupid (auto 5), menuitem, modifiergroup (lookups), **displayorder** (First to Fourth), isrequired (calc copy), iactive | |
| Order Master | orderid (auto 5), orderdate, **orderstatus** (text "1" to "4"), orderstatustext (formula), building/floor/pantry/room/seat/locationtype **as text**, plus their *_id ints, ordersummary (unused text) | Location is a denormalized snapshot |
| Order Item Detail | orderitemdetail_id (auto 6), order_id (int), menuitem_id (int), menuitem (name text), quantity | |
| Order Item Modifier | ordeitemmodifier_id (auto 6), orderitemdetail_id (int), modifier_id (int), modifiername (text) | |

Status formula (`cr844_ordermaster-FormulaDefinitions.yaml`): 1 New, 2 InProgress,
3 Completed, 4 Cancelled, and an unused 5.

## 3. Behaviour verified in the source

### 3.1 Customer ordering (Order Now v17)
- **QR context.** Reads `?d=<base64url>`. The decoded value is a query string with
  `BuildingID, Building, FloorID, Floor, RoomID, Room, PantryID, Pantry, LocationType`.
  A plain query-string fallback is accepted for testing. Seat is **not** read from the URL.
- **Menu.** All active menu items in a flat card grid (name and image only). There is no
  category grouping and no description shown. Image = first attached note.
- **Modifiers.** Fetches active MenuItem-ModifierGroup rows joined to active modifiers.
  Every group renders as a **radio group**, and "Add to Order" stays disabled until
  **every** group has a selection. `isrequired`, `selectiontype` and group `isactive` are
  ignored, and groups are not ordered.
- **Sweetener rule.** If groups headed "Sweetener" and "Sweetener Level" both exist:
  choosing **"No Sugar"** forces Level = **"None"** and disables the other levels. Any
  other sweetener disables "None". Matching is by case-insensitive heading and option text.
- **Cart.** Lines with the same item name and the same set of modifiers are merged by
  incrementing the quantity. "Remove" decrements by 1 (removing the line at 0). "Clear All".
- **Seat.** Looks up `room.seatnumberallocated` by RoomID. If Yes, the seat field is shown
  and required: digits only, 1 to 999. If there is no RoomID, it is not required. If the
  lookup fails, it is required (fail-safe).
- **Submit.** Creates an order (status "1", date now, location text and ids from the URL),
  then one detail row per cart line, then one modifier row per selected modifier. It then
  redirects to `/Order/order-confirmation?OrderID=<orderid>`. The writes are sequential
  and **not transactional**.
- Location-type labels: 1 Desk, 2 Lobby, 3 Meeting Room, 4 Reception, 5 Office.

### 3.2 Order confirmation (v2.7)
- Looks up the order by `OrderID` and shows the number, status badge and items with modifiers.
- **Cancel** is allowed only while the status is New (1), after a confirmation dialog. It sets the status to 4.
- 30-second auto-close countdown, then "close". The Back button is suppressed.
- Defect: the label map uses `5` for Completed, so a completed order shows "Unknown".

### 3.3 Operator dashboard (v6)
- Requires `?PantryID=`, otherwise shows a "No Pantry Configured" warning.
- Shows **today's** orders for that pantry in three columns: New, In Progress, and
  Completed (which also holds Cancelled).
- **Allowed transitions:** 1 to 2 or 4; 2 to 3 or 4; 3 and 4 are final. Cancelled cards say
  "Cancelled by customer".
- Item modifiers are sorted by the MenuItem-ModifierGroup `displayorder` of their group,
  then by name.
- **Refresh:** 30-second polling with a countdown, plus a manual refresh. **There is no
  push or real-time channel.** Fullscreen toggle (auto-enters on first tap).

### 3.4 Pantry config
- Lists pantries that are active and have no device yet (`isdeviceactive = false`).
  Shows the ID, name, floor and side.
- "Configure" sets `isdeviceactive = true` and generates the dashboard URL
  (`PantryID, PantryName, FloorID, Side`) with Copy and Open buttons.
- There is no "release device" action in the UI (it is done through the Pantry edit form).

### 3.5 QR generation
- Flow `GenerateRoomQRCode` (on Room add/modify): walks Room to Pantry to Floor to Building
  and writes `room.qrcode` as the Order-Now URL with the 9 parameters. The host
  `msheireb.powerappsportals.com` is hardcoded.
- The Room and Seat list scripts convert that URL into `?d=base64url(...)`, then render an
  image from the **external** service `api.qrserver.com`.

### 3.6 Order list (Order Details page)
- Read-only list: order id, date, status text, seat, room, floor, building, pantry,
  location type, and a summary built client-side as "item x qty (modifiers…)".

### 3.7 Security configuration (as exported)
- **Anonymous Users** web role has **Global create/read/write/delete** on **every** table,
  including orders, master data and menus. Table permissions are the same for all three roles.
- The page access rules that would restrict Building, Floor and Pantry Config are **inactive**.
- Sign-in is Microsoft Entra ID with open registration. Local login is disabled.
- `Webapi_disableAntiforgeryValidation = True` and `HTTP_Access_Control_Allow_Origin = *`.
- Effect: anyone with the URL can use the admin pages, the dashboard and the Web API.

## 4. Mapping to the replacement

| Source behaviour | Replacement | Status |
|---|---|---|
| Dataverse tables | EF Core entities + SQL Server migrations (SQLite until 2026-12-04); integer keys = the legacy auto-number IDs | Implemented |
| Calculated `*_id` columns | Navigation properties / foreign keys | Implemented |
| Order Now (QR `d`, menu, modifiers, sweetener, cart, seat) | `/Order/Order-Now` (legacy URL kept) | Implemented; see deviations |
| 3-table insert | One server-side transactional `POST` that re-validates everything | Implemented (improved) |
| Confirmation + customer cancel | `/Order/order-confirmation/{token}`, cancel only while New | Implemented (unguessable token) |
| Operator dashboard | `/Order/operator-dashboard?PantryID=`, **Staff/Admin sign-in required** | Implemented |
| 30 s polling | SignalR push (BRD requirement) **plus** 30 s polling fallback | Implemented |
| Pantry config | `/Order/Pantry-Config` (Admin), plus a "Release device" action | Implemented |
| QR flow + qrserver.com | QR content generated on the server (QRCoder), same `?d=` format, printable sheet | Implemented, no external call |
| Order list | `/Orders` (Staff/Admin) with summary, filters, paging | Implemented |
| Master/menu lists + forms | Admin CRUD screens (create, details, edit, activate/deactivate; no hard delete) | Implemented |
| Menu-item note image | Image upload stored in the database (type and size validated) | Implemented |
| Power BI home dashboard | **Not in export.** Replaced by a native consumption report (BRD) | Native report implemented |
| Entra ID / open registration | Local accounts, Staff and Admin roles, no public registration, CLI first-admin | Implemented per approved scope |

## 5. What the export does NOT contain

1. The **Power BI** report and dataset behind the Home page.
2. **Any data rows**: no buildings, rooms, menu categories, drinks, modifier groups, modifiers or historic orders
   (checked 2026-12-04: no `data.xml`, no row data in `customizations.xml`, no notes). The importer
   (`import-dataverse`) needs a separate Dataverse data export. See [DATA-IMPORT.md](DATA-IMPORT.md).
3. Menu **images** (stored as notes in Dataverse, i.e. data, not schema). The only images in the export are site
   web files: `MPD-logo-white.png` (used), plus the Power Pages stock `Cat-PC.png` and the default `Logo-sm-64.png` (not used).
4. Server-side **plug-ins**, business rules or classic workflows. None are present apart from
   the calculated columns and the one cloud flow.
5. Any **real-time** notification mechanism. The BRD asks for one, and the export only polls.
6. Any **consumption report** definition apart from the external Power BI link.
7. Inventory or stock management. This is absent, so it is not built.
8. Connection references and credentials for the flow (intentionally not exported).

## 6. Look and feel: what was taken from the export (2026-12-04)

The source pages were rendered from the exported templates in a local harness (Liquid templates, the exported CSS,
mock data) and screenshotted next to the new app. The visual reference used:

| Source component | Used for |
|---|---|
| Web file `GREY (1)` (theme SCSS) and `theme.css` | Colours: #335940 green (header, footer, buttons, links), #E2D7B5 beige, #605E5C, #323130. Arial typography. `button1` (filled green, radius 2, black on hover) and `button2` (outline). |
| Web file `MPD-logo-white.png` | Logo in the staff navbar and the green band on customer and dashboard pages (`wwwroot/img`). |
| Web template **Header** and the **Mobile Header** snippet | Staff navbar: green, logo + "PantryGo" (Arial 20, white), menu on the right, collapsing below 1200 px (`navbar-expand-xl`). The Order Now / Confirmation / Dashboard / Pantry Config pages get only the green logo band (Order Now: logo without title). |
| Web link set **Default** | Menu: Home · Master (Building, Floor, Pantry, Room-Location) · Menu (Menu Category, Menu Item, Modifier Group, Modifier, Menu Item Modifier Group) · Order (Order Details). The new app adds Seat-Location, Operator Dashboard, and an Admin menu (report, Pantry Config, QR codes, users) plus the user menu, because those pages need sign-in. |
| Web template **Footer** and the **Footer** snippet | Green footer "Copyright © {year}. All rights reserved." (on Order Now, the thin green strip variant; none on Confirmation or Dashboard). |
| Entity list pages (Building, Floor, …) | "X List" heading in bold green, table with a 2 px green border, green header row and soft green shadow, centred **Close** button. |
| **Order Now** template (v17) CSS | Beige "Scan…Order…Refresh" bar (Poppins), Inter font, 2-column cards (1 column edge to edge on phones), 16 px radius, 4:3 image box with "No Image" placeholder, bold names, bottom-sheet item dialog with grey option rows, grey-until-valid green "Add to Order" / "Place Order", cart panel. |
| **Order Confirmation** template (v2.7) CSS | Beige "Order Confirmation" bar, green rounded card (✅, "Order Placed!", order number, status pill), countdown card, "🛒 Your Order" card with green quantity pills, red-outline **Cancel Order** and green **Close**. |
| **Operator Dashboard** template (v6) CSS | Beige toolbar (title, pantry, date, Fullscreen, auto-refresh countdown, Refresh), yellow/blue/green column headers with counts, the card layout (location grid of grey boxes, items with blue modifier pills, status select and full-width **Update Status**, disabled "✅ Order Completed"). |
| **Pantry Config** template CSS | Centred 520 px column: green header card, yellow instructions card, Select Pantry dropdown, URL box with ⚙️ Configure / 📋 Copy URL / 🚀 Dashboard. |

Fonts: the source loads Inter and Poppins from Google Fonts. Here they are self-hosted (`wwwroot/lib/fonts`, SIL Open
Font License, licence files alongside) so the strict Content-Security-Policy and closed-network operation are kept.

Deliberate differences kept: the customer's location line under "Scan…Order…Refresh" (the source hides it), category chips
when there is more than one category, quantity +/− in the cart, the live-update indicator and a **Home** button on
the dashboard and Pantry Config, a **Configured Pantries** list with **Release** on Pantry Config, and a staff home page
in place of the Power BI embed, which is not in the export.
