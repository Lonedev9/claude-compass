# Progress log (resume point)

Each entry is a checkpoint, and each has a matching git commit on branch `claude/bold-ride-43vnzk`.

## 2026-12-03
- [x] Installed .NET SDK 10.0.404 (runtime 10.0.15). Network allowlist: builds.dotnet.microsoft.com, dot.net, ci.dot.net.
- [x] Extracted and inspected the export. Findings are in `docs/SOURCE-INVENTORY.md`.
- [x] Created solution `PantryGo.sln` (src/PantryGo.Web, tests/PantryGo.Tests). Packages pinned to 10.0.15 (net10.0 LTS).
- [x] Domain, EF Core (SQLite), Identity, and the `InitialCreate` migration.
- [x] Customer ordering and confirmation (`/Order/Order-Now`, `/Order/order-confirmation/{token}`).
- [x] Staff workflows: dashboard with SignalR plus polling, pantry config, orders list.
- [x] Admin CRUD, QR codes, users, consumption report, CLI (`create-admin`, `migrate`, `backup`, `seed-demo`).
- [x] Smoke-tested over HTTP and in headless Chromium. Fixed missing antiforgery tokens on admin forms and noisy CLI logging.
- [x] Automated tests green (`dotnet test`; 108 after the 2026-12-03 decisions).
- [x] `dotnet list package --vulnerable --include-transitive` is clean. SQLite 3.53.3 is logged at startup.
- [x] `win-x64` publish output checked (no database, keys or dev settings; in-process web.config).
- [x] Docs: README, OPERATIONS, DEPLOY-IIS, FINAL-REPORT.

- [x] Applied decisions: host `pantry.msheireb.com`, time zone `Arab Standard Time` (UTC+3), reprint QR codes,
      account plan (4 named admins + shared `admin` + one Staff login per pantry; email now optional),
      `deploy/appsettings.Production.json` added.

## 2026-12-04
- [x] Rendered the exported Power Pages templates in a local harness and took reference screenshots.
- [x] Restyled to match: theme GREY colours, Arial, MPD logo, green navbar/footer, Power Pages list style, and
      Order Now / Confirmation / Dashboard / Pantry Config per their templates. Inter and Poppins self-hosted (OFL). Commit "Restyle…".
- [x] Confirmed the ZIP has **no** menu or master-data rows and no notes (images), so nothing could be imported from it.
- [x] `import-dataverse` CLI: CMT data.zip/data.xml or per-table CSV/XLSX, keeps Dataverse IDs, note images or an
      images folder, dry run, automatic backup, one transaction, accounts and orders untouched. Docs in `docs/DATA-IMPORT.md`.
- [x] Tests: 125 passing (17 new import tests with synthetic data). Browser flow re-run: ordering, sweetener rule, push to dashboard, status change, zero CSP errors.

- [x] Branded QR images: per-room/seat link page with Copy link, upload/replace/revert, ZXing.Net verification, used in thumbnails, sheets and downloads. Migration `BrandedQrImages` (new table only).
- [x] Excel import/export for rooms and seats: export, template, preview, transactional apply, stale-preview guard, no deletions.
- [x] Backup ZIP download, validated restore with confirmation, maintenance gate, pre-restore backup, automatic rollback, offline `restore` CLI. web.config upload limit for that endpoint only.
- [x] Tests: 148 passing (23 new). Browser run of all three features, openpyxl/LibreOffice workbooks, CLI restore. No vulnerable packages.

## Next (requires decisions or access; see FINAL-REPORT §5)
- [ ] Receive the Dataverse data export (see DATA-IMPORT.md), dry-run it, then import (decide on order history).
- [ ] Decide the backup destination and whether a proxy sits in front of IIS.
- [ ] Staging deployment on Windows Server/IIS.
- [ ] User acceptance testing on real phones and tablets.

## How to resume
1. `export PATH=$HOME/.dotnet:$PATH`
2. `cd pantrygo && dotnet build && dotnet test`
3. Continue with the first unchecked item above.
