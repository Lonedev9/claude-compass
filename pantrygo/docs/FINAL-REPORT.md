# PantryGo ASP.NET Core replacement: final report

Date: 2026-12-03, updated 2026-12-04 (look and feel, Dataverse import; Excel import/export, backup and restore, branded QR images). Branch `claude/bold-ride-43vnzk`.

**Summary.** The replacement is implemented, builds without warnings, passes 148 automated tests, and
was exercised end to end in a real browser. It has **not** been deployed to Windows Server/IIS, not loaded
with real data, and not reviewed by users. It is ready for a **staging trial**, not for production cut-over.
The existing Power Pages application was not touched.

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
- Local accounts only; **no registration page and no default account**. The first admin is created on the server with `create-admin`, which prompts for the password without echoing it and refuses if an admin already exists. (T)
- Password policy (12+ characters, upper/lower/digit), lockout after 5 failures for 15 minutes, login rate limit, sessions invalidated on role change or disable. (T)
- Antiforgery on every POST (a smoke test caught admin forms missing it, which is now fixed and covered by a test), strict Content-Security-Policy with no inline script and no CDNs (zero CSP violations in the browser run), HSTS, nosniff, same-origin framing only (`frame-ancestors 'self'`), Referrer-Policy and Permissions-Policy. (T, B)
- SQLite in WAL mode, migrations at startup, online `backup` command with an integrity check, Data Protection keys persisted (DPAPI on Windows). (T)
- `dotnet list package --vulnerable --include-transitive`: **no known vulnerable packages**. All Microsoft packages are 10.0.15, with bundled SQLite 3.53.3 (SQLitePCLRaw 2.1.13). This version addresses the transitive SQLite advisory noted for EF Core SQLite 10.0.0.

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
| `BackupRestoreTests` | 7 | ZIP contents and checksum, restore over HTTP with confirmation, pre-restore copy and undo, 12 damaged/unsafe backups rejected (not a ZIP, truncated, `../` entry, extra entry, missing manifest, checksum, not SQLite, corrupt pages, newer migration, missing table, broken FKs, wrong manifest), size limit, injected failure → rollback and recovery, 503 during restore, older backup upgraded |
| `CliTests` | 4 | Real executable: `create-admin` policy, single-admin guard, `--additional`, hashed storage, `seed-demo` confirmation, `backup` integrity, `help`, `import-dataverse` dry run, backup first, accounts untouched |

Command: `dotnet test` gives **148 passed, 0 failed** (about 20 s). Unit and service tests use real SQLite built from the
migrations, not an in-memory fake.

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

**Not tested:** Windows Server/IIS hosting (the `win-x64` publish output was produced and inspected only); browsers other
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
4. **IIS deployment is unverified** (see [DEPLOY-IIS.md](DEPLOY-IIS.md)). The DPAPI key protection, WebSockets and file permissions paths run only on Windows.
5. **Single-server design:** one IIS worker process, because SQLite, in-memory SignalR groups and rate limits run in one process. This is fine for a building-scale pantry service. Scaling out needs SQL Server and a SignalR backplane.
6. **No email or notifications.** Password resets are done by an administrator. No inventory or stock (out of scope and absent from the source).
7. **Order data retention:** orders are kept indefinitely. Decide on a retention period if required.
8. **New features: limits.**
   - **Backups:** the online restore relies on the single worker process.
   - **Branded QR images:** verification needs the QR code to be machine-readable. Heavily stylised designs may read as *Not verified*, and such images need a phone test.
   - **Excel:** formulas are read as their cached values (Excel saves them), and only `.xlsx` is accepted (not `.xls`/`.csv`).
   - **Backup ZIP:** it holds password hashes and is not encrypted, so store it securely.
   - **Pre-restore copies:** they accumulate in `backups\` until removed by the retention job.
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
| 6 | Backup destination, retention, monitoring | **Not decided yet.** Local backups in `D:\PantryGoData\backups` work until then. |
| 7 | Reverse proxy or load balancer in front of IIS | **Not decided yet.** Leave `KnownProxies` empty if IIS faces clients directly. |
| 8 | Target server (Windows Server version, administrator, folder layout) | Still needed. |
| 9 | User acceptance testers and devices | Still needed. |
| 10 | Order retention period / privacy requirements | Still needed. |

**What the Dataverse export should contain.** The preferred source is the Configuration Migration Tool: a `data.zip` export of
the PantryGo tables (`cr844_*`: building, floor, pantry, room, seat, menu category, menu item, modifier group, modifier,
menu item–modifier group link) **plus the notes (annotation) attached to menu items**, which hold the images. A CSV/Excel
export per table also works if it includes the auto-number ID columns and the lookup columns, with photos supplied as files.
Step-by-step instructions: [DATA-IMPORT.md](DATA-IMPORT.md).

## 6. Suggested path to go-live

1. Deploy to a **staging** IIS server ([DEPLOY-IIS.md](DEPLOY-IIS.md)) and run its smoke test.
2. Run `import-dataverse` (dry run first) on the Dataverse export, then compare counts and spot-check rooms and menus.
3. Hold user acceptance testing with pantry staff on the real tablets and customers on real phones.
4. Take a backup and test a restore ([OPERATIONS.md](OPERATIONS.md)).
5. Cut over: reprint and replace the QR codes, and keep the Power Pages site read-only for a fallback period.
