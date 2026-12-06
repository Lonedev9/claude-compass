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

## 2026-12-06: conversion to SQL Server (myASP.NET .NET Pro)
- [x] Provider switched to EF Core SQL Server; SQLite migrations replaced by `InitialSqlServer`; explicit case-insensitive
      collation on name columns; filtered unique indexes; Data Protection keys in the database.
- [x] Secrets: `appsettings.Secrets.json` / `PANTRYGO_SECRETS_FILE` / environment; never committed, published or logged.
      Startup failures → 503 + `logs/startup-error.txt`; fast connection probe (a wrong password no longer costs 61 s); `/healthz`.
- [x] Logical backup (format 2) and transactional restore with permission checks; legacy SQLite ZIPs accepted;
      no `.bak` buttons. Unique server-backup names (bug found by the rollback test).
- [x] CLI from the administrator's computer: `check-db`, `transfer-sqlite`, `create-admin-script`, ZIP `backup`/`restore`;
      `migrate` also creates roles. `IDENTITY_INSERT` for imports with explicit IDs.
- [x] Tests ported to a disposable SQL Server 2022 (`PANTRYGO_TEST_SQLSERVER`), new SQL Server, startup, permission,
      concurrency and legacy-transfer tests with a real backup from the SQLite version: **166 passed, 0 failed**.
- [x] Published site run on SQL Server with transferred data in headless Chromium (ordering, live dashboard over
      WebSocket, admin pages, backup), zero console errors. `win-x64` self-contained publish inspected. No vulnerable packages.
- [x] `deploy/myaspnet/` settings, `deploy/sql/PantryGo-schema.sql` (verified idempotent), docs DEPLOY-MYASPNET,
      DATA-MIGRATION, TESTING; README, OPERATIONS, DEPLOY-IIS, FINAL-REPORT updated.
- [ ] **On the host (not done; requires access):** run the acceptance checklist in DEPLOY-MYASPNET §9 on a new site and
      database, including a restore; read the trial site's logs to establish the cause of its HTTP 500. Not production-ready until then.

## Next (requires decisions or access; see FINAL-REPORT §5)
- [ ] Receive the Dataverse data export (see DATA-IMPORT.md), dry-run it, then import (decide on order history).
- [ ] Decide the backup destination and whether a proxy sits in front of IIS.
- [ ] Staging deployment on myASP.NET (new site and database; see DEPLOY-MYASPNET.md).
- [ ] User acceptance testing on real phones and tablets.

## How to resume
1. `export PATH=$HOME/.dotnet:$PATH`
2. Start a disposable SQL Server and set `PANTRYGO_TEST_SQLSERVER` (docs/TESTING.md).
3. `cd pantrygo && dotnet build && dotnet test`
4. Continue with the first unchecked item above.
