# Deploying PantryGo to Windows Server / IIS

> Status: **these steps have not yet been carried out on a Windows server.** The publish output was
> produced and inspected for `win-x64`, and the app was built and tested on Linux. Treat the first deployment as a
> trial on a staging server (see the checklist in [FINAL-REPORT.md](FINAL-REPORT.md)).
>
> This application is separate from the Power Pages site. Nothing here changes the existing production
> Power Pages application, and both can run side by side until cut-over.

## 1. Server prerequisites

- Windows Server 2016 or later (IIS 10).
- IIS role with these features: **Web Server**, **WebSocket Protocol** (for live dashboard updates; without it the dashboard falls back to 30-second polling), and **Static Content**.
  ```powershell
  Install-WindowsFeature Web-Server, Web-WebSockets, Web-Static-Content, Web-Http-Errors, Web-Http-Logging, Web-Mgmt-Console
  ```
- The **ASP.NET Core 10.0 Hosting Bundle** (latest 10.0.x patch) from https://dotnet.microsoft.com/download/dotnet/10.0. Install it **after** IIS, then run `iisreset`.
- A TLS certificate for the public host name, `pantry.msheireb.com`.

## 2. Build the release package

Run this on any machine with the .NET 10 SDK:

```bash
cd pantrygo
dotnet test
dotnet publish src/PantryGo.Web -c Release -r win-x64 --self-contained false -o publish
```

`publish/` contains `PantryGo.Web.exe`, the DLLs (including the native `e_sqlite3.dll`), `wwwroot`, `appsettings.json` and `web.config`.
It never contains a database, Data Protection keys or `appsettings.Development.json`.

## 3. Folders and permissions

| Folder | Example | Purpose | App-pool identity needs |
|---|---|---|---|
| Site | `D:\Sites\PantryGo` | Contents of `publish/` | Read & execute |
| Data | `D:\PantryGoData` | `pantrygo.db`, `keys\`, `backups\` | **Modify** |

Keep the data folder **outside** the site folder, so that deployments cannot overwrite or delete it and IIS can never serve it.

```powershell
New-Item -ItemType Directory D:\Sites\PantryGo, D:\PantryGoData | Out-Null
# copy publish\* to D:\Sites\PantryGo
```

## 4. IIS site and application pool

```powershell
Import-Module WebAdministration
New-WebAppPool -Name PantryGo
Set-ItemProperty IIS:\AppPools\PantryGo -Name managedRuntimeVersion -Value ''          # No Managed Code
Set-ItemProperty IIS:\AppPools\PantryGo -Name processModel.loadUserProfile -Value $true  # needed for DPAPI-protected keys
Set-ItemProperty IIS:\AppPools\PantryGo -Name processModel.idleTimeout -Value '00:00:00' # keep dashboards connected
Set-ItemProperty IIS:\AppPools\PantryGo -Name startMode -Value AlwaysRunning
Set-ItemProperty IIS:\AppPools\PantryGo -Name processModel.maxProcesses -Value 1        # REQUIRED: see note
New-Website -Name PantryGo -PhysicalPath D:\Sites\PantryGo -ApplicationPool PantryGo -HostHeader pantry.msheireb.com -Port 443 -Ssl
# then bind the certificate to the https binding in IIS Manager (or with netsh / New-WebBinding -SslFlags 1)

icacls D:\Sites\PantryGo  /grant "IIS AppPool\PantryGo:(OI)(CI)RX"
icacls D:\PantryGoData    /grant "IIS AppPool\PantryGo:(OI)(CI)M"
```

> **One worker process only.** Keep `maxProcesses = 1`, with no web garden and no multiple servers behind a load
> balancer. SignalR groups, rate limits, SQLite writes and the restore maintenance mode are all handled within one process. Scaling out
> would need a different database and a SignalR backplane.

Add an HTTP (port 80) binding only if you want the app to redirect HTTP to HTTPS. The app does this itself, and sends HSTS.

## 5. Configuration

Copy [`deploy/appsettings.Production.json`](../deploy/appsettings.Production.json) to `D:\Sites\PantryGo\appsettings.Production.json`
and adjust `DataDirectory` if the data folder is elsewhere. Use this file rather than IIS environment variables, because
the server command line (`create-admin`, `backup`) reads it too:

```json
{
  "PantryGo": {
    "DataDirectory": "D:\\PantryGoData",
    "PublicBaseUrl": "https://pantry.msheireb.com",
    "TimeZone": "Arab Standard Time"
  }
}
```

- `PublicBaseUrl`: the address encoded into the QR codes this app prints. QR codes printed by the Power Pages site contain the Power Pages host name (`*.powerappsportals.com`), which cannot be pointed at your IIS server. They keep working only if that site redirects `/Order/Order-Now` to this application, which is a change to the Power Pages site and has not been made. Otherwise reprint the codes with **Admin → QR Code Sheet**. The `?d=` format is the same, so a redirect that keeps the query string is enough. See the final report.
- `TimeZone`: `Arab Standard Time` is the Windows ID for UTC+3 (Qatar; no daylight saving). It defines "today" for dashboards and reports. Do not confuse it with `Arabian Standard Time`, which is UTC+4.
- `KnownProxies`: only if a reverse proxy or load balancer terminates TLS in front of IIS, for example `"KnownProxies": ["10.0.0.5"]`. Without it, all customers would share the proxy's IP for rate limiting, and cookies would not be marked Secure.
- Other options are listed in [README.md](../README.md#configuration).

This file is not part of the publish output, so normal file-copy deployments keep it. Keep a copy with your server documentation.

## 6. First start and first administrator

```powershell
Start-WebAppPool PantryGo
cd D:\Sites\PantryGo
.\PantryGo.Web.exe migrate                     # optional: the site also migrates on start; prints the database path
.\PantryGo.Web.exe create-admin --username sami --display-name "Sami"   # see OPERATIONS.md §2 for the agreed accounts
```

Run the CLI as an administrator account on the server. If the database file was first created by the app pool,
the account you run the CLI as also needs Modify on `D:\PantryGoData`. Check that the `Database:` line printed
by each command shows `D:\PantryGoData\pantrygo.db`.

Browse to `https://pantry.msheireb.com/Account/Login` and sign in. See [OPERATIONS.md](OPERATIONS.md) for users, backups and restore.

## 7. Smoke test after deployment

1. As an administrator, create or import a building, floor, pantry, room and menu (or migrate the data, see the final report).
2. Under **Admin → QR Code Sheet**, open a room's **Open order page** on a phone, place an order, and see the confirmation page.
3. On a second device signed in as Staff, open the pantry's dashboard. The new order should appear within a second, and the header should show **Live** (if it shows **Polling**, check the WebSocket Protocol feature).
4. Move the order through In Progress → Completed.
5. Run `.\PantryGo.Web.exe backup` and check `integrity_check: ok`.
6. Set up the scheduled backup ([OPERATIONS.md §4](OPERATIONS.md#4-backups)).

## 8. Troubleshooting

| Symptom | Check |
|---|---|
| HTTP 500.19 / 500.30 at start | Hosting Bundle installed after IIS? Run `iisreset`. Look in the Event Log under "IIS AspNetCore Module V2". Enable `stdoutLogEnabled` temporarily. |
| "unable to open database file" | App pool lacks Modify on the data folder, or `DataDirectory` is wrong. |
| Users signed out after every recycle | `loadUserProfile` is false, or the `keys\` folder is not writable. |
| Dashboard shows "Polling" | WebSocket Protocol feature is missing, or a proxy blocks WebSockets. The 30-second polling still works. |
| QR codes point to the wrong host | Set `PantryGo:PublicBaseUrl`, then reprint. Branded QR images made from the old links show *Link changed since upload* and need new versions. |
| Backup upload fails with HTTP 404.13 | The ZIP is larger than `maxAllowedContentLength` for `Admin/Backup/Upload` in `web.config` (260 MB as shipped). Raise it together with `PantryGo:MaxBackupUploadMegabytes`, or use the offline `restore` command. |
| Every page shows "being restored" (503) | A restore is running, which usually takes seconds. If it persists, a restore failed and could not roll back: follow the offline procedure in OPERATIONS.md §5, then restart the app pool. |

## 9. Upgrading an existing installation to this version

This version adds the `BrandedQrImages` database migration, which creates one new table, `LocationQrImages`. Existing tables, data and accounts are not changed.

1. Take a backup: `PantryGo.Web.exe backup`.
2. Publish over the site folder, including the new `web.config`, which raises the upload limit for `Admin/Backup/Upload` only. If you maintain your own `web.config`, copy the second `<location path="Admin/Backup/Upload">` block from the shipped file.
3. Recycle the app pool. The migration runs at startup; if `PantryGo:AutoMigrate` is `false`, run `PantryGo.Web.exe migrate` first.
4. Make sure the app-pool identity can create the `staging` folder in the data directory. Modify rights on the data folder, as in §4, already allow this.

