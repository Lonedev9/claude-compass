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

## Next (requires decisions or access; see FINAL-REPORT §5)
- [ ] Receive a Dataverse data export, then write and test the import command (decide on order history).
- [ ] Decide the backup destination and whether a proxy sits in front of IIS.
- [ ] Staging deployment on Windows Server/IIS.
- [ ] Data import from a Dataverse data export.
- [ ] User acceptance testing on real phones and tablets.

## How to resume
1. `export PATH=$HOME/.dotnet:$PATH`
2. `cd pantrygo && dotnet build && dotnet test`
3. Continue with the first unchecked item above.
