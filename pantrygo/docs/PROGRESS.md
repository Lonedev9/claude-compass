# Progress log (resume point)

Each entry is a checkpoint; the matching git commit is on branch `claude/bold-ride-43vnzk`.

## 2026-12-03
- [x] Installed .NET SDK 10.0.404 (runtime 10.0.15). Network allowlist: builds.dotnet.microsoft.com, dot.net, ci.dot.net.
- [x] Extracted and inspected export; findings in `docs/SOURCE-INVENTORY.md`.
- [x] Created solution `PantryGo.sln` (src/PantryGo.Web, tests/PantryGo.Tests). Packages pinned to 10.0.15 (net10.0 LTS); `dotnet list package --vulnerable --include-transitive` clean.
- [ ] Domain + EF Core + Identity + migrations
- [ ] Customer ordering
- [ ] Staff workflows (dashboard, pantry config, orders, SignalR)
- [ ] Admin CRUD, QR, users, reports
- [ ] Tests green
- [ ] Docs + final report

## How to resume
1. `export PATH=$HOME/.dotnet:$PATH`
2. `cd pantrygo && dotnet build && dotnet test`
3. Continue with the first unchecked item above.
