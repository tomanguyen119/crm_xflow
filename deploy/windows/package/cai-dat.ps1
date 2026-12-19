# xFlow AI CRM - installs or updates the READY-BUILT package on Windows Server 2016+ (IIS 10) with SQL Server 2014 or newer.
# No Node.js, .NET SDK or Git is needed on the server: the API and the web app are already built.
# Run from the unzipped package, in an elevated PowerShell ("Run as administrator"):
#   powershell -ExecutionPolicy Bypass -File .\cai-dat.ps1
# Safe to run again; running it with a newer package updates the CRM (database, settings, files and backups are kept).
# Creates ONLY objects named xflow-crm-* / "xFlow CRM" (app pools, IIS sites, SQL database XFlowCrm and Windows logins,
# scheduled tasks); other IIS sites and databases (e.g. an ERP on the same SQL Server) are not touched.
# This wrapper asks the few questions of a first install, then runs install.ps1 (all options: install.ps1 / README.md).
# Steps for the administrator: DOC-TRUOC.txt. This file is ASCII only on purpose (Windows PowerShell 5.1 reads BOM-less files as ANSI).
[CmdletBinding()]
param(
    [string]$Domain = 'crm.xflow.vn',
    [string]$InstallRoot = 'C:\xflow-crm',
    # SQL Server instance on this machine: "." (default instance MSSQLSERVER) or ".\NAME". Asked / detected on first install.
    [string]$SqlInstance,
    [string]$AdminEmail,
    [string]$AdminPassword,
    # Free HTTPS certificate (Let's Encrypt, renewed automatically). Asked on first install; empty = HTTP for now, HTTPS later.
    [string]$LetsEncryptEmail,
    [string]$CertificateThumbprint,
    # Virus scanner for uploaded files (clamd). Detected on 127.0.0.1:3310 when not given.
    [string]$ClamAvHost,
    [switch]$AllowUnscannedUploads,
    # Do not download IIS URL Rewrite / ARR / Hosting Bundle (server without Internet: install them by hand, DOC-TRUOC.txt step 1).
    [switch]$NoDownload
)
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$pkg = $PSScriptRoot

$me = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host 'Mo PowerShell bang "Run as administrator" roi chay lai.' -ForegroundColor Red; exit 1
}
$logDir = Join-Path $InstallRoot 'logs'
New-Item -ItemType Directory -Force -Path $logDir | Out-Null
$log = Join-Path $logDir ('install-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.log')
Start-Transcript -Path $log | Out-Null

$code = 0
try {
    $version = (Get-Content (Join-Path $pkg 'version.txt') -TotalCount 1).Trim()
    $firstInstall = -not (Test-Path (Join-Path $InstallRoot 'api\appsettings.Production.json'))
    Write-Host "xFlow AI CRM $version -> $InstallRoot ($(if ($firstInstall) { 'cai dat moi' } else { 'cap nhat' }))"

    $a = @{ Domain = $Domain; InstallRoot = $InstallRoot }
    if (-not $NoDownload) { $a.InstallPrerequisites = $true }

    if ($firstInstall) {
        # SQL Server instance: the one given, else the only one on this machine, else ask
        if (-not $SqlInstance) {
            $names = @(Get-Service -ErrorAction SilentlyContinue | Where-Object { $_.Name -eq 'MSSQLSERVER' -or $_.Name -like 'MSSQL$*' } |
                ForEach-Object { if ($_.Name -eq 'MSSQLSERVER') { '.' } else { '.\' + $_.Name.Substring(6) } })
            if ($names.Count -eq 1) { $SqlInstance = $names[0] }
            elseif ($names.Count -gt 1) {
                Write-Host "May nay co nhieu SQL Server: $($names -join ', ')"
                $SqlInstance = Read-Host 'Nhap ten instance se dung cho CRM (vi du . hoac .\SQLEXPRESS)'
            } else { throw 'Khong tim thay SQL Server tren may nay. Cai SQL Server (DOC-TRUOC.txt buoc 1) roi chay lai.' }
        }
        Write-Host "SQL Server: $SqlInstance"
        $a.SqlInstance = $SqlInstance

        if (-not $AdminEmail) { $AdminEmail = Read-Host 'Email quan tri CRM (dung de dang nhap lan dau)' }
        if (-not $AdminPassword) {
            while ($true) {
                $s1 = Read-Host 'Mat khau quan tri (it nhat 10 ky tu, co chu hoa, chu thuong, so va ky tu dac biet)' -AsSecureString
                $s2 = Read-Host 'Nhap lai mat khau' -AsSecureString
                $p1 = [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($s1))
                $p2 = [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($s2))
                if ($p1 -ne $p2) { Write-Host 'Hai lan nhap khong khop.' -ForegroundColor Yellow; continue }
                if ($p1.Length -lt 10 -or $p1 -cnotmatch '[A-Z]' -or $p1 -cnotmatch '[a-z]' -or $p1 -notmatch '\d' -or $p1 -notmatch '[^A-Za-z0-9]') {
                    Write-Host 'Mat khau chua du manh.' -ForegroundColor Yellow; continue
                }
                $AdminPassword = $p1; break
            }
        }
        $a.AdminEmail = $AdminEmail; $a.AdminPassword = $AdminPassword

        if (-not $ClamAvHost -and -not $AllowUnscannedUploads) {
            $tcp = New-Object Net.Sockets.TcpClient
            try { if ($tcp.ConnectAsync('127.0.0.1', 3310).Wait(2000)) { $ClamAvHost = '127.0.0.1' } } catch { } finally { $tcp.Dispose() }
            if ($ClamAvHost) { Write-Host 'May quet virus ClamAV: 127.0.0.1:3310' }
            else {
                Write-Host 'Chua thay may quet virus ClamAV (127.0.0.1:3310) - xem DOC-TRUOC.txt buoc 1e.' -ForegroundColor Yellow
                $ans = Read-Host 'Van cai dat va cho phep tai file len KHONG quet virus? (y/N)'
                if ($ans -notmatch '^[yY]') { throw 'Da dung. Cai ClamAV roi chay lai, hoac them -ClamAvHost <dia chi>.' }
                $AllowUnscannedUploads = $true
            }
        }

        if (-not $LetsEncryptEmail -and -not $CertificateThumbprint) {
            Write-Host "HTTPS mien phi (Let's Encrypt) can ten mien $Domain da tro ve IP may nay va mo cong 80, 443 (DOC-TRUOC.txt buoc 3)."
            $LetsEncryptEmail = Read-Host 'Email nhan canh bao het han chung chi (de trong = tam chay HTTP, bat HTTPS sau)'
        }
    }
    if ($SqlInstance -and -not $a.ContainsKey('SqlInstance')) { $a.SqlInstance = $SqlInstance }
    if ($ClamAvHost) { $a.ClamAvHost = $ClamAvHost }
    if ($AllowUnscannedUploads) { $a.AllowUnscannedUploads = $true }
    if ($CertificateThumbprint) { $a.CertificateThumbprint = $CertificateThumbprint }
    elseif ($LetsEncryptEmail) { $a.LetsEncryptEmail = $LetsEncryptEmail }
    elseif ($firstInstall) { $a.AllowHttp = $true; Write-Host 'Tam chay HTTP. Bat HTTPS: chay lai cai-dat.ps1 -LetsEncryptEmail <email>.' -ForegroundColor Yellow }

    & (Join-Path $pkg 'install.ps1') @a
    Write-Host ''
    Write-Host 'DONE' -ForegroundColor Green
    Write-Host "Nhat ky cai dat: $log"
} catch {
    $code = 1
    Write-Host ''
    Write-Host "LOI: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host "Xem nhat ky: $log (va Event Viewer > Windows Logs > Application, nguon 'IIS AspNetCore Module V2')."
} finally {
    Stop-Transcript | Out-Null
    # the transcript header repeats the command line: never keep a password typed there; only administrators read install logs
    if ($AdminPassword) {
        $t = [IO.File]::ReadAllText($log)
        if ($t.Contains($AdminPassword)) { [IO.File]::WriteAllText($log, $t.Replace($AdminPassword, '********')) }
    }
    & icacls.exe $log /inheritance:r /grant:r '*S-1-5-32-544:(F)' '*S-1-5-18:(F)' | Out-Null
}
exit $code
