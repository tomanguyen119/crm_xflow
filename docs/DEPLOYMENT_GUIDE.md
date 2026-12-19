# xFlow AI CRM – Deployment guide

Components: **SQL Server 2014 or newer** (2022 recommended; schemas `sec, core, crm, sales, intg, wf, mkt, discovery`), the **API** (ASP.NET Core 8,
`backend/`), and the **web** front end (React SPA served by nginx, which also proxies `/api`). Database migrations
(`backend/src/XFlow.Crm.Infrastructure/Database/Migrations/*.sql`) run automatically on API start-up
(`Database:MigrateOnStartup=true`, journal table `dbo.SchemaVersions`).

| Artifact | Purpose |
|---|---|
| `backend/Dockerfile` | Multi-stage API image, non-root (uid 1654), port 8080, `HEALTHCHECK` on `/health` |
| `deploy/frontend.Dockerfile` | Builds `frontend/` (`npm ci && npm run build` → `dist`) and serves it from unprivileged nginx (port 8080) |
| `deploy/nginx/default.conf.template` | SPA fallback, `/api` reverse proxy, gzip, cache rules and security headers (CSP, X-Frame-Options, ...) |
| `docker-compose.yml` | `sqlserver` + `api` + `web` + `backup` (+ optional `backup-offsite` profile) on one host |
| `.env.example` | Every configuration key (no secrets) |
| `.github/workflows/ci.yml` | Backend build + tests against a SQL Server service container, frontend lint/build/test, image builds, compose validation, API smoke test, Playwright E2E against a published API + built front end |
| `.github/workflows/perf.yml` | Manual (`workflow_dispatch`) k6 load test (`tools/perf`), results as an artifact — see TEST_REPORT §7 |
| `deploy/backups/` | Backup / restore / restore-test / off-site scripts used by the `backup` and `backup-offsite` compose services (section 4) |

## 1. Configuration reference

Configuration comes from `appsettings.json` and is overridden by environment variables (`Section__Key`).

| Key | Required | Notes |
|---|---|---|
| `ConnectionStrings__Crm` | yes | SQL Server connection string. Use `Encrypt=true`; `TrustServerCertificate=true` only with a self-signed cert on a private network |
| `Database__MigrateOnStartup` | – | default `true`. Set `false` on all but one instance if you prefer running migrations from a release job |
| `Database__CreateIfMissing` | – | `true` only for the first start against an empty server |
| `Jwt__SigningKey` | yes | ≥ 32 random chars. Changing it logs everybody out |
| `Jwt__Issuer`, `Jwt__Audience`, `Jwt__AccessTokenMinutes`, `Jwt__RefreshTokenDays` | – | token settings |
| `Security__DataEncryptionKey` | yes | ≥ 32 random chars. AES-GCM key for secrets stored in the DB (integration HMAC secrets, provider passwords, 2FA secrets, discovery API keys). **Back it up separately from the database** |
| `Bootstrap__AdminEmail`, `Bootstrap__AdminPassword`, `Bootstrap__AdminName` | first start | first administrator account; remove the password from the environment after the first login |
| `Cors__Origins__0..n` | yes | public origin(s) of the web app |
| `Storage__RootPath`, `Storage__MaxUploadMb` | – | file storage folder (a volume / shared disk) and upload limit (keep nginx `client_max_body_size` in line) |
| `Storage__ClamAv__Host`, `Storage__ClamAv__Port` | compose: `clamav` | ClamAV daemon that scans every upload (default port 3310). docker-compose runs the `clamav` service and sets it; set `CLAMAV_HOST=` (empty) in `.env` only to disable scanning (in `Production` this also requires `Storage__AllowUnscannedUploads=true`, see 5.1). Without scanning files are stored as `SKIPPED` and **cannot be shared with customers** (project documents require a `CLEAN` scan); infected files are refused. On IIS/Windows point it at a ClamAV server (clamd) reachable on the network. The first start downloads signatures (several minutes, outbound `database.clamav.net`); uploads in that window get scan status `ERROR` |
| `Workers__Enabled` | – | background workers (outbox dispatcher, automation, website sync, lead discovery scheduler). Exactly **one** instance must run them |
| `Swagger__Enabled` | – | `false` in production |
| `Discovery__WorkerIntervalSeconds`, `Discovery__RawRetentionDays`, `Discovery__TimeZone`, `Discovery__RunLockMinutes`, `Discovery__WebsiteUseProxy` | – | see `docs/modules/discovery.md` |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | behind a proxy | `true` so the API sees the client IP / scheme from `X-Forwarded-*` (audit log, rate limiting) |
| `RateLimiting__Api__Enabled` | – | default `true`: global API rate limits, see 5.1 |
| `RateLimiting__Api__{Authenticated,Anonymous,AiChat,Export,Upload,PublicTracking}__PermitLimit` / `__WindowSeconds` | – | defaults 600 / 120 / 20 / 10 / 30 / 60 requests per 60 s, see 5.1 |
| `RateLimiting__Api__TrustForwardedHeaders` | – | default `false`. Leave `false` when `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` (docker-compose, the client IP is already resolved). `true` only when the API sits directly behind one trusted proxy **without** that setting: the last `X-Forwarded-For` entry is then used as the client IP for the per-IP limits |
| `DistributedState__Provider` | multi-instance | `Memory` \| `SqlServer` \| `Redis`. Empty: `Redis` when `Redis__Configuration` is set, otherwise `Memory`. Shared counters (integration rate limits, OAuth failure counters, discovery source limits) and `IDistributedCache`, see 5.1 |
| `Redis__Configuration`, `Redis__InstanceName` | with Redis | StackExchange.Redis connection string (e.g. `redis:6379,password=…,ssl=true`) and key prefix (default `xflow:`) |
| `Storage__AllowUnscannedUploads` | – | default `false`. In `Production` the API **refuses to start** without `Storage__ClamAv__Host` unless this is `true` (explicitly accepting unscanned uploads; `/health` then reports `Degraded`) |
| `Auth__RefreshCookie__Secure` | – | default `true` (Secure flag of the session cookies) |
| `Auth__RefreshCookie__ReturnTokenInBody` | – | default `true` for one release: also return the refresh token in the JSON body for older clients. Set `false` once all clients use the cookie |
| `Integration__OAuth__TokenMinutes`, `Integration__OAuth__FailedAttemptsPerMinute` | – | defaults 15 (1–60) / 20: lifetime of integration OAuth2 access tokens and failed token requests allowed per IP per minute |

| `Messaging__AllowPrivateSmtpHosts` | legacy | default `false`: the SMTP host must resolve to a **public** IP address (checked when connecting) or be allowed by `Network__PrivateAllowlist` with purpose `SMTP` (preferred). `true` lets SMTP connect anywhere, including `localhost` — honoured only in `Development`; in any other environment the API refuses to start with it |
| `Network__PrivateAllowlist__{i}__target`, `Network__PrivateAllowlist__{i}__purposes__{j}` | on-premise | private hosts/networks that outbound integrations may reach, per purpose — see 1.1 |
| `Delivery__SlaRecalcInlineLimit`, `Delivery__SlaRecalcBatchSize` | – | defaults 200 / 100: open tickets re-timed inside a holiday change request; above the limit the work is queued for the outbox worker in batches |
| `Email__RequireVerifiedDomainForMarketing` | – | default `true`: marketing email (campaigns, marketing workflow steps) is sent only when the default sending domain is `VERIFIED` (SPF, DKIM, DMARC checked by live DNS lookup). Set `false` only for a test environment |
| `Email__DnsServers` | – | optional comma-separated DNS server IPs used to verify sending domains (default: the host's resolvers). Use a public resolver (e.g. `1.1.1.1,8.8.8.8`) when the internal resolver serves a split-horizon zone; outbound UDP/TCP 53 must be open |
| `Email__WebhookMaxBodyBytes`, `Email__WebhookToleranceMinutes` | – | defaults 2 MB / 15 min: largest accepted provider delivery webhook and allowed clock skew of signed SendGrid / Mailgun timestamps |
| `Workspace__ReminderScanIntervalMinutes`, `Workspace__RetentionIntervalHours` | – | defaults 1 / 6: appointment and payment-due reminder scan, and the data-retention job (it purges only when *Automatic purge* is on in System > Reminders & retention). Both run on the worker instance (`Workers__Enabled=true`) |

Provider credentials (SMTP, Zalo, SMS, e-sign, Google Places ...) are **not** environment variables: administrators enter
them in the application (stored encrypted in `core.Settings` / `discovery.Sources`).

**Outbound connections (SSRF protection).** Workflow webhooks, Zalo ZNS, SMS, the AI provider (`baseUrl`) and website sync callbacks
only connect to public IP addresses: the host is resolved when connecting and loopback, private, link-local (cloud metadata
`169.254.169.254`), CGNAT, documentation/benchmark ranges and IPv6 forms that hide such an address (IPv4-mapped, NAT64, 6to4,
Teredo) are refused; redirects are not followed and no HTTP proxy is used for these clients. Provider endpoints and callback URLs
therefore have to be reachable on a public address, unless they are listed in `Network:PrivateAllowlist` (section 1.1 below).
Changing a provider endpoint (Zalo/SMS `apiUrl`, SMTP host/port, AI `baseUrl`) requires the `settings.manage` permission and
clears the stored secrets of that provider, which must be re-entered.

### 1.0. Email platform (providers, sending domains, delivery webhooks)

* Email API keys (SendGrid, Amazon SES, Mailgun) are entered in *Automation > Email platform > Providers*, stored encrypted like the
  other providers. API calls go through the public-address guard (purpose `MESSAGING`); outbound HTTPS to `api.sendgrid.com`,
  `email.{region}.amazonaws.com`, `api.mailgun.net` / `api.eu.mailgun.net` and `sns.{region}.amazonaws.com` (SNS signing certificates and
  subscription confirmation) must be allowed by the firewall.
* Delivery webhooks are anonymous public endpoints `/api/public/email-events/{sendgrid|ses|mailgun}`; the reverse proxy must forward
  `/api/public/` to the API (the default nginx config already does) and must not strip the `X-Twilio-Email-Event-Webhook-*` headers.
  Requests are accepted only with a valid provider signature (see `docs/INTEGRATION_GUIDE.md` section 17).
* Domain verification uses live DNS queries (DnsClient.NET, no cache, 5 s timeout, TCP fallback): allow outbound DNS from the API host.
* With no sending domain registered every email keeps using SMTP. Register and verify the sending domain before the first
  marketing campaign: with `Email__RequireVerifiedDomainForMarketing=true` campaigns cannot be scheduled until it is `VERIFIED`.

### 1.1. Cho phép địa chỉ nội bộ khi cài đặt on-premise (`Network:PrivateAllowlist`)

Mặc định danh sách rỗng: CRM chỉ kết nối ra địa chỉ IP công khai. Khi máy chủ AI, cổng SMS/Zalo, relay SMTP, webhook của workflow
hoặc website nhận callback đồng bộ nằm trong mạng nội bộ của khách hàng, quản trị hệ thống khai báo từng đích được phép, kèm
**mục đích** (purpose) được dùng:

| Purpose | Kết nối áp dụng |
|---|---|
| `INTEGRATION_CALLBACK` | callback đồng bộ tới website/ứng dụng tích hợp (Integration hub) |
| `AI` | nhà cung cấp AI (`baseUrl` của AI Agent Center, sinh nội dung trong automation) |
| `WEBHOOK` | hành động "gọi webhook" của workflow |
| `MESSAGING` | Zalo ZNS, SMS |
| `SMTP` | máy chủ gửi email |

- `target` là **một tên máy chính xác** (ví dụ `ai.noibo.local`; chỉ khớp đúng tên đó, không khớp tên miền con) hoặc **một dải CIDR / một IP**
  (ví dụ `10.20.0.0/16`, `192.168.1.25`, `fd12:3456::/48`). Với tên máy, địa chỉ phân giải ra vẫn được kiểm tra lúc kết nối.
- `purposes` là danh sách mục đích; bỏ trống = mọi mục đích ở bảng trên. Một đích chỉ dùng được cho đúng mục đích đã khai.
- **Không bao giờ được phép**, kể cả khi khai báo: loopback (`127.0.0.0/8`, `::1`, `localhost`), link-local (`169.254.0.0/16`, `fe80::/10`),
  địa chỉ metadata của cloud (`169.254.169.254`, `fd00:ec2::254`), `0.0.0.0`, multicast, và các dạng IPv6 nhúng IPv4 (khai báo dải IPv4 trực tiếp).
- Mục đích `DISCOVERY` (thu thập lead từ web công khai) **không** được khai báo: ứng dụng từ chối khởi động.
- Cấu hình được kiểm tra khi khởi động (`ValidateOnStart`): đích hoặc mục đích không hợp lệ làm ứng dụng dừng ngay với thông báo chỉ rõ
  phần tử lỗi, ví dụ `Network:PrivateAllowlist:1:target '169.254.0.0/16' covers loopback, link-local, metadata or other never-allowed addresses ...`. Khi khởi động, log ghi danh sách đang hiệu lực
  (`Network:PrivateAllowlist effective entries (...)`).
- Kết nối bị chặn báo lỗi `Connection to non-public host '<host>' is blocked (not in Network:PrivateAllowlist for <PURPOSE>).`

Ví dụ `appsettings.Production.json`:

```json
{
  "Network": {
    "PrivateAllowlist": [
      { "target": "10.20.0.0/16", "purposes": [ "AI", "WEBHOOK" ] },
      { "target": "smtp.noibo.local", "purposes": [ "SMTP" ] },
      { "target": "192.168.1.40", "purposes": [ "MESSAGING", "INTEGRATION_CALLBACK" ] }
    ]
  }
}
```

Tương đương bằng biến môi trường (Docker / IIS):

```bash
Network__PrivateAllowlist__0__target=10.20.0.0/16
Network__PrivateAllowlist__0__purposes__0=AI
Network__PrivateAllowlist__0__purposes__1=WEBHOOK
Network__PrivateAllowlist__1__target=smtp.noibo.local
Network__PrivateAllowlist__1__purposes__0=SMTP
Network__PrivateAllowlist__2__target=192.168.1.40
Network__PrivateAllowlist__2__purposes__0=MESSAGING
Network__PrivateAllowlist__2__purposes__1=INTEGRATION_CALLBACK
```

`Messaging__AllowPrivateSmtpHosts=true` (SMTP tới mọi địa chỉ, kể cả loopback) chỉ còn dùng được ở môi trường `Development` (và test).
Ở mọi môi trường khác API **từ chối khởi động** khi gặp cờ này và chỉ cách thay thế: khai báo relay SMTP trong `Network:PrivateAllowlist`
với purpose `SMTP`, ví dụ `Network__PrivateAllowlist__0__target=10.0.5.25`, `Network__PrivateAllowlist__0__purposes__0=SMTP`.

## 2. Docker deployment (single host)

Prerequisites: Docker Engine 24+ with Compose v2, 4 vCPU / 8 GB RAM minimum (SQL Server needs ≥ 2 GB).

```bash
git clone <repo> xflow-crm && cd xflow-crm
cp .env.example .env            # fill in every empty value; chmod 600 .env
openssl rand -base64 48         # use for Jwt__SigningKey and Security__DataEncryptionKey (different values)
sudo chown 10001:0 deploy/backups   # SQL Server container user must be able to write backups
docker compose up -d --build
docker compose ps               # sqlserver/api/web healthy
docker compose logs -f api      # "Applied migration ..." on first start
```

* The web container listens on `WEB_BIND:WEB_PORT` (default `127.0.0.1:8080`). Put a TLS reverse proxy in front (section 5).
* SQL Server is not published to the host. For admin access publish `127.0.0.1:1433:1433` temporarily or use `docker compose exec sqlserver /opt/mssql-tools18/bin/sqlcmd -C ...`.
* After the first successful start set `Database__CreateIfMissing=false` and remove `Bootstrap__AdminPassword` from `.env`.
* Use a licensed edition in production: `MSSQL_PID=Standard|Enterprise|<key>` (Developer edition is not licensed for production), or point `ConnectionStrings__Crm` to an existing SQL Server and remove the `sqlserver` service.

Upgrade: `git pull && docker compose build && docker compose up -d` (migrations run on start; take a backup first – section 4).
Rollback: re-deploy the previous image tag (`TAG=...`) – migrations are forward-only, so restore the pre-upgrade backup if the new version changed the schema.

## 3. IIS deployment (Windows Server)

**Automated (recommended): `deploy/windows/`.** `tools/build-windows-package.sh` (or the GitHub workflow *Windows Server package*,
artifact `xflow-crm-iis-package`) builds `xflow-crm-iis-<date>-<commit>.zip` with the API, the web app, the guided installer
`cai-dat.ps1` + `DOC-TRUOC.txt` (steps in Vietnamese, same layout as the ConBase website package) and `install.ps1` / `backup.ps1` / `restore.ps1`.
`cai-dat.ps1` detects the SQL Server instance and a local ClamAV, asks for the admin account and the Let's Encrypt e-mail, logs to
`C:\xflow-crm\logs\install-*.log` (password removed) and runs `install.ps1`.
`install.ps1` (Windows PowerShell 5.1, Windows Server 2016+) installs IIS + Hosting Bundle + URL Rewrite + ARR (`-InstallPrerequisites`),
creates the database and Windows logins, writes `appsettings.Production.json` with generated secrets, sets up the two IIS sites
(API on `127.0.0.1:5080`, web site with the ARR proxy and the nginx security headers), HTTPS (Let's Encrypt via win-acme, an existing
certificate or self-signed for tests) and the backup schedule in Task Scheduler (full daily, differential 6 h, log 15 min, storage zip,
cleanup). Re-running it with a newer package upgrades in place. SQL Server 2014 is supported (the production server runs it): the backend uses
no T-SQL newer than 2014 (guarded by `SqlServer2014CompatibilityTests`), the workflow runs the whole backend suite on a real SQL Server
2014, and the local connection to a 2014 instance uses `Encrypt=false` (2014 without TLS 1.2 updates cannot negotiate TLS with .NET 8).
Every package is installed on a fresh Windows Server with SQL Server 2014 and with 2022 by the workflow (HTTPS checks, Playwright E2E through IIS, backups as SYSTEM, restore test, upgrade). Step-by-step guide (Vietnamese):
`deploy/windows/README.md`. The manual steps below describe the same setup.

1. Install **IIS** (Web Server role, incl. *WebSocket Protocol*), the **ASP.NET Core 8 Hosting Bundle** (then `iisreset`) and, for the SPA, the **URL Rewrite** and **Application Request Routing (ARR)** modules.
2. Publish the API: `dotnet publish backend/src/XFlow.Crm.Api -c Release -o C:\publish\crm-api` and copy it to e.g. `D:\sites\crm-api`.
3. Application pool `xflow-crm-api`: *No Managed Code*, *Integrated*, Start Mode *AlwaysRunning*, Idle Time-out `0`, identity `ApplicationPoolIdentity`. Turn off overlapping recycle **only** if the pool runs workers (avoids two worker instances during recycle) – or better, keep workers on a separate pool/instance.
4. Site (or application `/api`) bound to the publish folder. Grant `IIS AppPool\xflow-crm-api` *Modify* on the storage folder (e.g. `D:\crm-storage`) and *Read* on the site folder.
5. Environment variables – in `web.config` (keep the file out of source control) or as machine-level environment variables:

```xml
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <location path="." inheritInChildApplications="false">
    <system.webServer>
      <handlers>
        <add name="aspNetCore" path="*" verb="*" modules="AspNetCoreModuleV2" resourceType="Unspecified" />
      </handlers>
      <aspNetCore processPath="dotnet" arguments=".\XFlow.Crm.Api.dll" stdoutLogEnabled="false" stdoutLogFile=".\logs\stdout" hostingModel="inprocess">
        <environmentVariables>
          <environmentVariable name="ASPNETCORE_ENVIRONMENT" value="Production" />
          <environmentVariable name="ConnectionStrings__Crm" value="Server=SQL01;Database=XFlowCrm;Integrated Security=true;Encrypt=true" />
          <environmentVariable name="Jwt__SigningKey" value="..." />
          <environmentVariable name="Security__DataEncryptionKey" value="..." />
          <environmentVariable name="Cors__Origins__0" value="https://crm.example.com" />
          <environmentVariable name="Storage__RootPath" value="D:\crm-storage" />
          <environmentVariable name="Workers__Enabled" value="true" />
        </environmentVariables>
      </aspNetCore>
      <security><requestFiltering><requestLimits maxAllowedContentLength="52428800" /></requestFiltering></security>
    </system.webServer>
  </location>
</configuration>
```

   With `Integrated Security=true` create a SQL login for `IIS APPPOOL\xflow-crm-api` (or a domain service account used as the pool identity).
   Protect secrets: restrict NTFS ACLs on `web.config` to Administrators + the pool identity, or encrypt the section with `aspnet_regiis -pe`.
6. Front end: copy `frontend/dist` to a second site (e.g. `D:\sites\crm-web`). Add a URL Rewrite rule that proxies `^api/(.*)` to the API site (ARR, *Enable proxy*) and a fallback rule that rewrites non-file requests to `/index.html`. Add the response headers from `deploy/nginx/default.conf.template` (CSP, `X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff`, `Referrer-Policy`, `Permissions-Policy`) under *HTTP Response Headers*. Alternatively host the API under the same site as application `/api`.
7. Bind HTTPS (certificate in the machine store), redirect HTTP → HTTPS, enable HSTS. Check `https://crm.example.com/health` → `Healthy`.

## 4. SQL Server setup, backup and restore

**Setup**
* SQL Server 2014 SP3 or newer (2022 recommended; Standard or higher for production; 2014 is out of Microsoft support since 9 July 2024), collation `SQL_Latin1_General_CP1_CI_AS` or `Vietnamese_CI_AS` (all text columns are `NVARCHAR` where Vietnamese text is stored).
* Create the database and a dedicated login instead of `sa`:

```sql
CREATE DATABASE XFlowCrm;
ALTER DATABASE XFlowCrm SET RECOVERY FULL;
ALTER DATABASE XFlowCrm SET READ_COMMITTED_SNAPSHOT ON;   -- readers (dashboards) do not block writers
CREATE LOGIN xflow_crm WITH PASSWORD = '<strong password>', CHECK_POLICY = ON;
USE XFlowCrm; CREATE USER xflow_crm FOR LOGIN xflow_crm; ALTER ROLE db_owner ADD MEMBER xflow_crm;  -- db_owner: migrations create schemas/tables
```

  (If migrations are run by a separate release identity, the runtime login only needs `db_datareader`, `db_datawriter` and `EXECUTE`.)
* Enable TLS on SQL Server and use `Encrypt=true` in the connection string.

**Backup strategy** (RPO ≤ 15 min, RTO ≤ 1 h):

| Backup | Schedule | Retention |
|---|---|---|
| Full (`WITH COMPRESSION, CHECKSUM`) | daily 01:00 | 14 days local, 90 days off-site |
| Differential | every 6 h | 7 days |
| Transaction log | every 15 min | 7 days |
| `DBCC CHECKDB` | weekly | – |
| Storage folder (`Storage__RootPath` volume) | daily, same time as the full backup | 90 days |
| `.env` / `Security__DataEncryptionKey` | on every change, in a password vault | permanent |

**Docker: the `backup` service** (`docker-compose.yml`, scripts in `deploy/backups/scripts`, details in `deploy/backups/README.md`)
runs the schedule above inside a second `mssql/server` container (same image as the database, so `sqlcmd` and the SQL Server
user uid 10001 match). Backups are written server-side by SQL Server to `/var/opt/mssql/backup` = `./deploy/backups` on the host
(`sudo chown -R 10001:0 deploy/backups` once), with `CHECKSUM`, optional `COMPRESSION` / `ENCRYPTION`, then `RESTORE VERIFYONLY`
and a `.sha256` file per backup.

| Variable (`.env`) | Default | Meaning |
|---|---|---|
| `BACKUP_DB` | `XFlowCrm` | Database to back up |
| `BACKUP_SQL_USER` / `BACKUP_SQL_PASSWORD` | `sa` / `MSSQL_SA_PASSWORD` | Login used for backups (needs `db_backupoperator` + `VIEW SERVER STATE`; sysadmin for the restore test) |
| `BACKUP_FULL_AT` | `01:00` | Daily full backup time (`BACKUP_TZ`, default `Asia/Ho_Chi_Minh`) |
| `BACKUP_DIFF_EVERY_HOURS` | `6` | Differential backups |
| `BACKUP_LOG_EVERY_MINUTES` | `15` | Log backups (database must be in `FULL` recovery; in `SIMPLE` they are skipped with a warning) |
| `BACKUP_CHECKDB_WEEKDAY` | `7` | Weekly `DBCC CHECKDB` (1 = Monday … 7 = Sunday, 03:00); empty disables |
| `BACKUP_RESTORE_TEST_WEEKDAY` | `6` | Weekly automatic restore test (04:00); empty disables |
| `BACKUP_RETENTION_FULL_DAYS` / `_DIFF_DAYS` / `_LOG_DAYS` / `_STORAGE_DAYS` | `14` / `7` / `7` / `14` | Local retention (the newest full backup is never deleted) |
| `BACKUP_COMPRESSION` | `true` | `WITH COMPRESSION` (not available on Express) |
| `BACKUP_ENCRYPT_CERT` | empty | Server certificate for `WITH ENCRYPTION (AES_256)`; back up the certificate and its private key separately |

The storage volume (uploaded files) is archived to `deploy/backups/storage/` with the full backup. The container's health check
(`backup-health.sh`) turns unhealthy when the last full backup is older than 26 h, a log backup is older than three intervals or the
last job failed — alert on `docker compose ps` / the Docker health status. Manual runs:

```bash
docker compose exec backup bash /var/opt/mssql/backup/scripts/backup.sh full      # full | diff | log | checkdb | storage | prune
docker compose exec backup bash /var/opt/mssql/backup/scripts/restore-test.sh     # restore into XFlowCrm_restoretest, CHECKDB, compare row counts, drop
docker compose exec backup bash /var/opt/mssql/backup/scripts/restore.sh XFlowCrm_restored --stopat "2026-12-01T09:12:00"
```

`restore.sh <target> [--stopat <time>] [--replace]` restores the newest full backup, the newest differential after it and all later
log backups (checksums verified first); restoring over the live database needs `--replace` and stopped API containers.

**Off-site copy:** `cp deploy/backups/rclone/rclone.conf.example deploy/backups/rclone/rclone.conf` (fill in S3 / Azure Blob / GCS /
SFTP credentials, `chmod 600`), then `docker compose --profile offsite up -d`. The `backup-offsite` service copies new `.bak/.trn/.sha256`
and storage archives every `BACKUP_OFFSITE_EVERY_MINUTES` (15) to `BACKUP_RCLONE_REMOTE` (default `offsite:xflow-crm-backups`), never
overwrites remote files (use a bucket with object lock / immutability) and deletes remote copies older than
`BACKUP_OFFSITE_RETENTION_DAYS` (90). Scripts and the rclone configuration are never uploaded.

Without Docker, schedule the same statements with SQL Server Agent (or cron calling `deploy/backups/scripts/backup.sh` with
`SQL_HOST`, `SQL_PASSWORD`, `BACKUP_DIR` set; the directory must be the same path for the script and SQL Server).

**Restore manually** (file names carry the UTC time; or use `restore.sh`; test it at least monthly — the scheduled restore test does this weekly):

```sql
RESTORE DATABASE XFlowCrm FROM DISK = '/var/opt/mssql/backup/XFlowCrm/full/XFlowCrm_full_20261201T180000Z.bak' WITH NORECOVERY, REPLACE;
RESTORE DATABASE XFlowCrm FROM DISK = '/var/opt/mssql/backup/XFlowCrm/diff/XFlowCrm_diff_20261202T000000Z.bak' WITH NORECOVERY;
RESTORE LOG XFlowCrm FROM DISK = '/var/opt/mssql/backup/XFlowCrm/log/XFlowCrm_log_20261202T021500Z.trn' WITH NORECOVERY;
-- ... remaining log backups in order, optionally WITH STOPAT = '2026-12-02T09:12:00' (server time)
RESTORE DATABASE XFlowCrm WITH RECOVERY;
```

Restore the matching storage-folder backup and start the API with the **same** `Security__DataEncryptionKey`
(otherwise encrypted secrets can no longer be read and must be re-entered).

## 5. HTTPS and reverse proxy

* Terminate TLS at a reverse proxy / load balancer (nginx, Traefik, Caddy, Azure Application Gateway, IIS ARR) in front of the `web` container. TLS 1.2+, HSTS (`max-age=31536000; includeSubDomains`), HTTP → HTTPS redirect.
* Forward `Host`, `X-Forwarded-For`, `X-Forwarded-Proto`; keep `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` on the API.
* Only the web container is exposed; the API and SQL Server stay on the internal network.
* Website integration endpoints (`/api/integration/v1/...`) are served through the same host; restrict by IP at the proxy if the partner websites have fixed IPs (the API additionally enforces API keys, HMAC signatures and per-application IP allowlists).
* Example edge nginx server block:

```nginx
server {
  listen 443 ssl http2;
  server_name crm.example.com;
  ssl_certificate     /etc/letsencrypt/live/crm.example.com/fullchain.pem;
  ssl_certificate_key /etc/letsencrypt/live/crm.example.com/privkey.pem;
  ssl_protocols TLSv1.2 TLSv1.3;
  add_header Strict-Transport-Security "max-age=31536000; includeSubDomains" always;
  client_max_body_size 50m;
  location / {
    proxy_pass http://127.0.0.1:8080;
    proxy_set_header Host $host;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    proxy_set_header X-Forwarded-Proto https;
    proxy_read_timeout 300s;
  }
}
```

### 5.1. Security hardening

**Global API rate limiting** (`RateLimiting:Api`). Every `/api/v1` request counts against a per-user window (authenticated,
default 600/min) or a per-IP window (anonymous: login, refresh, password reset; default 120/min). Stricter windows apply on top:
AI chat turns 20/min, exports (`format=xlsx|pdf|csv` or an `/export` path) 10/min, multipart uploads 30/min, all per user; the
public endpoints under `/api/public` (tracking pixels, unsubscribe, quotation views, provider callbacks) 60/min per IP. A rejected
request gets `429` `application/problem+json` with `code: "rate_limited"`, `category`, `retryAfterSeconds` and a `Retry-After`
header, and is logged as a warning (`XFlow.Crm.Security.RateLimit`). `/health` and the website integration API are not counted
here (the integration API has its own per-application limit). These windows are **per API instance**; with N replicas the
effective limit is N × the value, so size them per instance. Behind a reverse proxy keep `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` (as docker-compose does),
otherwise every anonymous user shares the proxy's IP; do not also set `RateLimiting__Api__TrustForwardedHeaders=true` then, because
the remaining `X-Forwarded-For` entries come from the client and could be spoofed.

**Distributed state** (`DistributedState:Provider`). Counters that must be shared by all instances (integration application rate
limits, OAuth failed-attempt counters, discovery source per-minute limits) and the `IDistributedCache` use one provider:

| Provider | Use | Storage |
|---|---|---|
| `Memory` | single instance (default without Redis) | process memory; lost on restart |
| `SqlServer` | several instances, no Redis | tables `core.RateLimitCounters` and `core.DistributedCache` (migration `1160`); one `MERGE` per counted request |
| `Redis` | several instances, high traffic | Redis (`Redis__Configuration`); atomic Lua `INCRBY` + `PEXPIRE`; `IDistributedCache` = StackExchangeRedis |

An unknown provider name stops the API at startup. With `SqlServer`, `core.RateLimitCounters` keeps one row per key and window;
expired rows are removed by the counter writes themselves.

**Upload scanning fail-fast.** In `ASPNETCORE_ENVIRONMENT=Production` the API refuses to start when `Storage__ClamAv__Host` is
empty, with a message naming `Storage:ClamAv:Host` and `Storage:AllowUnscannedUploads`. To run without scanning on purpose set
`Storage__AllowUnscannedUploads=true`: the API starts, logs a warning, and `GET /health` returns `Degraded` with the check
`file-scanning` ("Uploads are not virus-scanned…"). `/health` now returns JSON (`status`, `checks[]`); load balancers keep using
the HTTP status (200 for Healthy/Degraded, 503 for Unhealthy).

**Session cookies and CSRF.** Sign-in, refresh and password change set two cookies:

* `xflow_rt` – the refresh token: `HttpOnly`, `Secure`, `SameSite=Strict`, `Path=/api/v1/auth` (JavaScript cannot read it; only
  the refresh and logout calls carry it);
* `xflow_csrf` – a random CSRF token readable by the web app (`Path=/`). `POST /api/v1/auth/refresh` and `/auth/logout` with the
  cookie must send the same value in the `X-CSRF-Token` header, otherwise `403` with `code: "csrf_failed"`.

The web app keeps the access token in memory only and no longer stores the refresh token in `localStorage` (a token stored by the
previous release is used once and removed). Because the cookie is `SameSite=Strict` and scoped to `/api/v1/auth`, **the web app must
be served from the same site as the API** (the provided nginx proxies `/api` on the same host). `Cors__Origins__*` must list the
exact origin; CORS allows credentials and exposes `ETag` and `Retry-After`. For one release the refresh token is still returned in
the JSON body (`Auth__RefreshCookie__ReturnTokenInBody=true`) and accepted from the body, so mobile/script clients keep working;
switch it off once they use the cookie.

**Optimistic concurrency.** Price lists, SLA policies, checklist templates, roles (details and permissions) and project documents
(classify, share) carry a `rowVersion`; an update must send the value it read and gets `409` (`code: "conflict"`) when someone else
changed the row meanwhile (`400` when it is missing). System settings stored in `core.Settings` (workspace settings, provider
settings, lead scoring, customer health, renewals, bounce policy) return an `ETag` header; the web app sends it back as `If-Match`
and gets `409` on a concurrent change. `If-Match` is optional for API scripts in this release. Integrations or scripts that update
the five tables above must be changed to send `rowVersion`.

## 6. Secrets and key rotation

* Never commit `.env`, `web.config` with secrets or `appsettings.*.json` with secrets (`.gitignore` covers `.env*` and `appsettings.Local.json`). Prefer a secret store (Docker/Swarm secrets, Kubernetes secrets, Azure Key Vault, Windows DPAPI-encrypted config) that injects the environment variables.
* **`Jwt__SigningKey`**: rotate every 6–12 months or on suspicion of leak. Rotation invalidates all issued access tokens immediately (they are signed with the old key); clients obtain new ones through the refresh flow or by signing in again.
* **`Security__DataEncryptionKey`**: protects secrets stored in the database. Changing it makes existing encrypted values unreadable, so rotate by: (1) export the list of configured integrations/providers, (2) deploy the new key, (3) re-enter provider credentials, discovery API keys and regenerate integration HMAC secrets (Integration > Applications > Rotate key), (4) users with 2FA re-enroll. Plan it as a maintenance window.
* **Website integration API keys / HMAC secrets**: rotate per application from the admin UI; share the new key with the website team over a secure channel.
* **Provider keys (Google Places, SMTP, SendGrid / SES / Mailgun, Zalo, SMS)**: rotate at the provider (for SendGrid / Mailgun also the webhook verification / signing key), then update them in the admin UI. Restrict the Google API key to the *Places API (New)* and to the server's egress IP.
* **SQL login password**: change the login password, update `ConnectionStrings__Crm`, restart the API.

* **Sign-in sessions**: on suspicion of a stolen token, sign the user's sessions out (Users > sessions button, or the user's own profile > Sign-in sessions) and reset the password; access tokens of a revoked session stop working within `Jwt__StampCacheSeconds` (default 60 s).

## 7. Scaling and background workers

* The API is stateless (JWT auth; files on `Storage__RootPath`), so it scales horizontally behind a load balancer. With more than one instance, `Storage__RootPath` must be a shared volume (NFS/SMB/Azure Files) and the instances must share the same `Jwt__SigningKey` and `Security__DataEncryptionKey`.
* Set `Workers__Enabled=true` on **exactly one** instance (e.g. a dedicated `api-worker` service with the same image and no public traffic) and `false` on the web-facing replicas. Outbox and discovery processing use row locks / leases (`LockedUntil`) as an extra safety net, but message frequency caps and schedules assume a single worker.
* Set `Database__MigrateOnStartup=true` only on the worker instance (or run migrations once from a release job) to avoid concurrent migration attempts.
* Compose example: duplicate the `api` service as `api-worker` with `Workers__Enabled=true`, set `Workers__Enabled=false` on `api`, then `docker compose up -d --scale api=3`.
* SQL Server: enable `READ_COMMITTED_SNAPSHOT`; size `tempdb` (one file per core up to 8); monitor index fragmentation monthly. Reporting queries use covering indexes created by migration `0700`.

## 8. Logging and monitoring

* Logs go to stdout/stderr (`docker compose logs`, IIS: enable `stdoutLogEnabled` only for troubleshooting or configure the Windows Event Log provider). Ship container logs with the Docker logging driver (e.g. `json-file` with rotation `max-size=50m,max-file=5`, or Loki / Elasticsearch / Azure Monitor).
* Levels: `Logging__LogLevel__Default=Information`, `Microsoft.AspNetCore=Warning`. Unhandled errors are logged with the request `traceId`, which is also returned in every error response (`problem+json`) – ask users for it.
* Business audit trail: `core.AuditLogs` (who changed what, from which IP). Keep it for at least 1 year; archive older rows. Retention periods for the audit log (minimum 365 days), integration logs, message logs and notifications are set in System > Reminders & retention; use *Preview row counts* before a purge, take a backup first if the rows must be archived, and note that every purge is itself audited (`retention.purged`).
* Health: `GET /health` (API, also proxied by the web container) – use it for the load balancer, Docker `HEALTHCHECK` and an external uptime monitor.
### 8.1. Metrics and tracing (OpenTelemetry)

The API has OpenTelemetry built in (`Infrastructure/TelemetrySetup.cs`). **Nothing is registered unless an exporter is configured**
(no overhead by default). Configure with `Telemetry__*` keys (`.env.example`):

| Key | Default | Meaning |
|---|---|---|
| `Telemetry__ServiceName` | `xflow-crm-api` | `service.name` resource attribute |
| `Telemetry__OtlpEndpoint` | empty | OTLP collector (OpenTelemetry Collector, Grafana Alloy, Tempo/Jaeger, a hosted APM) — enables metrics **and** traces push |
| `Telemetry__OtlpProtocol` | `grpc` | `grpc` (port 4317) or `http/protobuf` (4318) |
| `Telemetry__OtlpHeaders` | empty | `k1=v1,k2=v2` (e.g. API key of a hosted backend — keep in `.env`, not in git) |
| `Telemetry__Tracing` | `true` | Traces (only with OTLP): ASP.NET Core requests (except `/health` and the metrics path), outgoing HttpClient, SqlClient, outbox dispatch spans |
| `Telemetry__TraceSampleRatio` | `1.0` | Parent-based ratio sampler (0–1) |
| `Telemetry__Prometheus__Enabled` | `false` | Prometheus scrape endpoint (metrics only) |
| `Telemetry__Prometheus__Path` | `/metrics` | Scrape path |
| `Telemetry__Prometheus__Port` | empty | Serve the endpoint **only** on this port; add it to `ASPNETCORE_HTTP_PORTS` (e.g. `8080;9464`) and do not publish it through nginx / the reverse proxy |
| `Telemetry__Prometheus__ScrapeToken` | empty | Require `Authorization: Bearer <token>` (≥ 24 chars); wrong/missing token → 401 |

Enabling Prometheus without a port **or** a token is refused at start-up, so the endpoint is never public by accident. Prometheus job:

```yaml
- job_name: xflow-crm
  static_configs: [{ targets: ['api:9464'] }]
  authorization: { credentials_file: /etc/prometheus/xflow-crm.token }   # only when ScrapeToken is set
```

Metrics (Prometheus names; OTLP uses the dotted names `crm.outbox.events`, ...):

| Metric | Labels | Meaning |
|---|---|---|
| `http_server_request_duration_seconds` | `http_route`, `http_request_method`, `http_response_status_code` | ASP.NET Core requests (+ `http_client_request_duration_seconds` for provider calls) |
| `crm_outbox_events_total` | `result` = processed / retry / failed, `event_type` | Outbox (domain event) dispatch throughput |
| `crm_outbox_backlog` | – | Events PENDING/PROCESSING in `wf.DomainEvents` (measured by the dispatch worker) |
| `crm_worker_runs_total`, `crm_worker_run_duration_seconds` | `worker`, `result` = ok / error | Background worker loops (`automation.dispatch`, `automation.scheduler`) |
| `crm_messages_total` | `channel`, `status`, `purpose` | Email / Zalo / SMS sends (SENT, FAILED, SKIPPED_…) |
| `crm_integration_requests_total` | `endpoint`, `status`, `http_status` | Website integration requests (PROCESSED, DUPLICATE, REPLAYED, REJECTED, FAILED) |
| `crm_ai_tokens_total` | `model`, `source` = chat / text, `kind` = input / output / cache_read / cache_write | AI token usage |
| `crm_ai_requests_total` | `source`, `result` | AI provider calls (`result` = ok / error) |

Suggested alerts (PromQL):

* outbox stuck: `crm_outbox_backlog > 500 for 15m`, or `increase(crm_outbox_events_total{result="failed"}[15m]) > 0`
* worker down: `increase(crm_worker_runs_total{worker="automation.dispatch"}[10m]) == 0` (only on the instance with `Workers__Enabled=true`)
* worker errors: `increase(crm_worker_runs_total{result="error"}[15m]) > 3`
* message failures: `sum(increase(crm_messages_total{status="FAILED"}[1h])) by (channel) > 10`
* integration rejections spike: `sum(increase(crm_integration_requests_total{status="REJECTED"}[15m])) by (endpoint) > 50`
* AI errors / token burn: `increase(crm_ai_requests_total{result="error"}[15m]) > 5`, `increase(crm_ai_tokens_total[1d])` against the budget
* HTTP: 5xx ratio from `http_server_request_duration_seconds_count{http_response_status_code=~"5.."}`, p95 latency per route

* Also alert on: health check failures, failed integration sync (`intg.IntegrationSyncLogs.Status='DEAD'`), failed discovery runs (`discovery.CampaignRuns.Status='FAILED'`), SQL Server disk space, the `backup` container turning unhealthy (section 4), certificate expiry.

## 9. Production checklist

- [ ] `.env` / `web.config` filled; secrets random (≥ 32 chars), stored in a vault, file permissions restricted
- [ ] `ASPNETCORE_ENVIRONMENT=Production`, `Swagger__Enabled=false`
- [ ] Dedicated SQL login (not `sa`), `Encrypt=true`, licensed SQL Server edition, `READ_COMMITTED_SNAPSHOT ON`
- [ ] First start done → `Database__CreateIfMissing=false`, `Bootstrap__AdminPassword` removed, admin password changed, 2FA enabled for admins
- [ ] HTTPS with valid certificate, HTTP → HTTPS redirect, HSTS; only the web container reachable from outside
- [ ] `Cors__Origins__*` = the real public origin(s) only
- [ ] ClamAV reachable (`Storage__ClamAv__Host`): upload a test file and check its scan status is `CLEAN`
- [ ] `/health` returns `Healthy` (not `Degraded` because of `Storage__AllowUnscannedUploads`)
- [ ] More than one API instance: `DistributedState__Provider=SqlServer` or `Redis` on every instance; `RateLimiting__Api__*` reviewed per instance; behind a proxy `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` (and `RateLimiting__Api__TrustForwardedHeaders` left `false`)
- [ ] Web app served on the same site as `/api` (session cookie is `SameSite=Strict`); after all clients use the cookie set `Auth__RefreshCookie__ReturnTokenInBody=false`
- [ ] `Workers__Enabled=true` on exactly one instance; `Storage__RootPath` on a persistent (shared) volume
- [ ] `backup` service healthy (full / differential / log on schedule), off-site copy configured (`--profile offsite`), `restore-test.sh` passed; storage folder and encryption key backed up
- [ ] Monitoring: `/health` uptime check, log shipping, Prometheus (internal port + scrape token) or OTLP configured, alerts listed in section 8.1
- [ ] Data retention periods reviewed (System > Reminders & retention) and matched to the organisation's record-keeping policy
- [ ] Website integration applications: API keys generated, HMAC enabled, IP allowlists where possible
- [ ] Provider credentials (SMTP/Zalo/SMS/Google Places) entered in the admin UI and tested; discovery sources reviewed for provider terms
- [ ] Email: sending domain registered, DNS records (SPF, DKIM, DMARC) published and the domain `VERIFIED`; delivery webhook of the provider registered and a test event received (Email platform > Delivery events)
- [ ] CI pipeline green on the release commit; image tag recorded for rollback
