# Deploying PantryGo to your own Windows Server / IIS

For shared hosting (myASP.NET and similar, no server command line), use [DEPLOY-MYASPNET.md](DEPLOY-MYASPNET.md)
instead. This guide is for a server you administer. Since the SQL Server conversion, the app needs a **SQL Server
database** (on the same server or elsewhere); the connection string is configured as described in
[DEPLOY-MYASPNET.md §4](DEPLOY-MYASPNET.md#4-connection-string-and-other-secrets).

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
- SQL Server 2016 or later (Express is enough), with an empty database and a login that owns it (`db_owner`).

## 2. Build the release package

Run this on any machine with the .NET 10 SDK:

```bash
cd pantrygo
dotnet test
dotnet publish src/PantryGo.Web -c Release -r win-x64 --self-contained false -o publish
```

`publish/` contains `PantryGo.Web.exe`, the DLLs, `wwwroot`, `appsettings.json` and `web.config`. (The SQLite library is still
included, only to read old SQLite backups.) It never contains a database, Data Protection keys, `appsettings.Secrets.json` or
`appsettings.Development.json`.

## 3. Folders and permissions

| Folder | Example | Purpose | App-pool identity needs |
|---|---|---|---|
| Site | `D:\Sites\PantryGo` | Contents of `publish/` | Read & execute |
| Data | `D:\PantryGoData` | `backups\`, `staging\`, `logs\` (and `keys\` with the FileSystem key store) | **Modify** |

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
> balancer. SignalR groups, rate limits and the restore maintenance mode are handled within one process. Scaling out
> would need a SignalR backplane and shared rate limiting; the SQL Server database itself is not the limit.

Add an HTTP (port 80) binding only if you want the app to redirect HTTP to HTTPS. The app does this itself, and sends HSTS.

## 5. Configuration

Copy [`deploy/appsettings.Production.json`](../deploy/appsettings.Production.json) to `D:\Sites\PantryGo\appsettings.Production.json`
and adjust `DataDirectory` if the data folder is elsewhere. Put the connection string in `D:\Sites\PantryGo\appsettings.Secrets.json`
(readable only by Administrators and the app-pool identity), or in a file outside the site folder named by the
`PANTRYGO_SECRETS_FILE` environment variable. Use files rather than IIS environment variables, because the command
line (`create-admin`, `backup`) reads them too:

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

Run the CLI as an account that can read `appsettings.Secrets.json` and write to `D:\PantryGoData`. Check that the
`Database:` line printed by each command names the production server and database. The same commands also work from
an administrator's own computer against the database, if SQL Server accepts remote connections.

Browse to `https://pantry.msheireb.com/Account/Login` and sign in. See [OPERATIONS.md](OPERATIONS.md) for users, backups and restore.

## 7. Smoke test after deployment

1. As an administrator, create or import a building, floor, pantry, room and menu (or migrate the data, see the final report).
2. Under **Admin → QR Code Sheet**, open a room's **Open order page** on a phone, place an order, and see the confirmation page.
3. On a second device signed in as Staff, open the pantry's dashboard. The new order should appear within a second, and the header should show **Live** (if it shows **Polling**, check the WebSocket Protocol feature).
4. Move the order through In Progress → Completed.
5. Run `.\PantryGo.Web.exe backup` and `.\PantryGo.Web.exe check-db`.
6. Set up the scheduled backup ([OPERATIONS.md §4](OPERATIONS.md#4-backups)).

## 8. Troubleshooting

| Symptom | Check |
|---|---|
| HTTP 500.19 / 500.30 at start | Hosting Bundle installed after IIS? Run `iisreset`. Look in the Event Log under "IIS AspNetCore Module V2". Enable `stdoutLogEnabled` temporarily. |
| HTTP 503 "cannot reach its database" | Read `D:\PantryGoData\logs\startup-error.txt`: missing connection string, login failed, database missing, or no permission to apply migrations. |
| Users signed out after every recycle | With `KeyStore` = `FileSystem`: `loadUserProfile` is false, or the `keys\` folder is not writable. The default `Database` store avoids this. |
| Dashboard shows "Polling" | WebSocket Protocol feature is missing, or a proxy blocks WebSockets. The 30-second polling still works. |
| QR codes point to the wrong host | Set `PantryGo:PublicBaseUrl`, then reprint. Branded QR images made from the old links show *Link changed since upload* and need new versions. |
| Backup upload fails with HTTP 404.13 | The ZIP is larger than `maxAllowedContentLength` for `Admin/Backup/Upload` in `web.config` (260 MB as shipped). Raise it together with `PantryGo:MaxBackupUploadMegabytes`, or use the `restore` command from your computer. |
| Every page shows "being restored" (503) | A restore is running, which usually takes seconds. A failed restore is rolled back by SQL Server and the page returns to normal; restart the app pool if it does not. |

## 9. Upgrading from the SQLite version

The SQLite version kept its data in `D:\PantryGoData\pantrygo.db`. This version does not read that file at runtime.

1. Download a backup from the old site (**Admin → Backup & Restore**), then stop the site.
2. Create the SQL Server database and configure the connection string (§5).
3. Publish this version over the site folder, then move the data with `transfer-sqlite` as described in
   [DATA-MIGRATION.md](DATA-MIGRATION.md). Keep `pantrygo.db` and the backup ZIP until the new site has been accepted.
4. Start the site. Everybody signs in once more (the old Data Protection keys are not carried over).
