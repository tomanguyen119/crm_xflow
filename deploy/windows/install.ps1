<#
.SYNOPSIS
  Installs or upgrades xFlow AI CRM on Windows Server 2016 or later (IIS + ASP.NET Core 8 + SQL Server).

.DESCRIPTION
  Run from the extracted release package (the folder holding this script, api\ and web\), in an elevated
  Windows PowerShell 5.1 prompt. The script is idempotent: run it again with a newer package to upgrade.

  What it sets up:
    * IIS site "xflow-crm-api"  : the API (ASP.NET Core in-process), bound to 127.0.0.1:<ApiPort> only.
    * IIS site "xflow-crm-web"  : the React app for <Domain>; /api/* and /health are proxied to the API with ARR.
    * appsettings.Production.json next to the API with generated secrets (kept on upgrade, ACL-restricted).
    * SQL Server database + logins (when -SqlInstance is used, the default) and scheduled backups (Task Scheduler).
    * HTTPS: Let's Encrypt via win-acme (-LetsEncryptEmail), an existing certificate (-CertificateThumbprint)
      or a self-signed one for tests (-SelfSignedCertificate).

  Full walkthrough (Vietnamese): README.md in this package.

.EXAMPLE
  .\install.ps1 -InstallPrerequisites -Domain crm.xflow.vn -SqlInstance localhost `
      -AdminEmail admin@xflow.vn -LetsEncryptEmail it@xflow.vn -ClamAvHost 127.0.0.1

.EXAMPLE
  # upgrade: extract the new package and run again (secrets, database and certificate are kept)
  .\install.ps1 -Domain crm.xflow.vn
#>
[CmdletBinding()]
param(
    [string]$Domain = 'crm.xflow.vn',
    [string]$InstallRoot = 'C:\xflow-crm',

    # SQL Server on this machine, Windows authentication (the person running the script must be sysadmin).
    [string]$SqlInstance = 'localhost',
    [string]$DatabaseName = 'XFlowCrm',
    # Alternative: a complete connection string (remote SQL Server / SQL login). The database setup step is then skipped.
    [string]$SqlConnectionString = '',
    [switch]$CreateDatabaseIfMissing,

    # First administrator (first install only). The password is removed from the config after the first successful start.
    [string]$AdminEmail = '',
    [string]$AdminPassword = '',
    [string]$AdminName = 'Administrator',

    # Virus scanning of uploads. Production refuses to start without one of the two.
    [string]$ClamAvHost = '',
    [int]$ClamAvPort = 3310,
    [switch]$AllowUnscannedUploads,

    # HTTPS (pick one). Without any of them use -AllowHttp (internal tests only: session cookies are then not Secure).
    [string]$LetsEncryptEmail = '',
    [string]$CertificateThumbprint = '',
    [switch]$SelfSignedCertificate,
    [switch]$AllowHttp,

    [int]$ApiPort = 5080,
    [string]$BackupDirectory = '',
    [switch]$SkipBackupTasks,
    [switch]$InstallPrerequisites,
    [int]$StartupTimeoutSeconds = 600
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$PackageRoot = $PSScriptRoot
$ApiPool = 'xflow-crm-api'
$WebPool = 'xflow-crm-web'
$ApiSite = 'xflow-crm-api'
$WebSite = 'xflow-crm-web'
$ApiDir = Join-Path $InstallRoot 'api'
$WebDir = Join-Path $InstallRoot 'web'
$StorageDir = Join-Path $InstallRoot 'storage'
$LogDir = Join-Path $InstallRoot 'logs'
$ConfigDir = Join-Path $InstallRoot 'config'
$ScriptDir = Join-Path $InstallRoot 'scripts'
$ToolsDir = Join-Path $InstallRoot 'tools'
if (-not $BackupDirectory) { $BackupDirectory = Join-Path $InstallRoot 'backups' }
$AppSettingsPath = Join-Path $ApiDir 'appsettings.Production.json'
$UseLocalSql = [string]::IsNullOrWhiteSpace($SqlConnectionString)

function Write-Step([string]$text) { Write-Host ''; Write-Host "==> $text" -ForegroundColor Cyan }
function Write-Ok([string]$text) { Write-Host "    $text" -ForegroundColor Green }
function Write-Note([string]$text) { Write-Host "    $text" -ForegroundColor Yellow }

function Assert-Administrator {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    if (-not (New-Object Security.Principal.WindowsPrincipal($id)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Run this script in an elevated PowerShell prompt (Run as administrator).'
    }
}

function New-Secret([int]$bytes = 48) {
    $buf = New-Object byte[] $bytes
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($buf) } finally { $rng.Dispose() }
    return [Convert]::ToBase64String($buf)
}

function Invoke-Download([string]$url, [string]$target) {
    Write-Host "    downloading $url"
    (New-Object Net.WebClient).DownloadFile($url, $target)
}

function Invoke-Robocopy([string]$from, [string]$to, [string[]]$extra) {
    $rcArgs = @($from, $to, '/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP', '/R:3', '/W:2') + $extra
    & robocopy.exe @rcArgs | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "robocopy $from -> $to failed (exit code $LASTEXITCODE)" }
    $global:LASTEXITCODE = 0
}

function Invoke-Sql([string]$connectionString, [string]$sql, [switch]$Scalar) {
    $conn = New-Object System.Data.SqlClient.SqlConnection $connectionString
    try {
        $conn.Open()
        $cmd = $conn.CreateCommand()
        $cmd.CommandText = $sql
        $cmd.CommandTimeout = 600
        if ($Scalar) { return $cmd.ExecuteScalar() }
        [void]$cmd.ExecuteNonQuery()
    } finally { $conn.Dispose() }
}

function Wait-Http([string]$url, [string]$hostHeader, [int]$timeoutSeconds) {
    $deadline = (Get-Date).AddSeconds($timeoutSeconds)
    $last = ''
    while ((Get-Date) -lt $deadline) {
        try {
            $req = [Net.HttpWebRequest]::Create($url)
            $req.Timeout = 30000
            $req.AllowAutoRedirect = $false
            if ($hostHeader) { $req.Host = $hostHeader }
            $res = $req.GetResponse()
            $reader = New-Object IO.StreamReader($res.GetResponseStream())
            $body = $reader.ReadToEnd(); $reader.Dispose(); $res.Close()
            return $body
        } catch [Net.WebException] {
            $last = $_.Exception.Message
            if ($_.Exception.Response) {
                $r = $_.Exception.Response
                $code = [int]$r.StatusCode
                $reader = New-Object IO.StreamReader($r.GetResponseStream())
                $last = "HTTP $code " + $reader.ReadToEnd(); $reader.Dispose(); $r.Close()
            }
        }
        Start-Sleep -Seconds 5
    }
    throw "No healthy answer from $url within $timeoutSeconds s. Last result: $last. See the Windows Application event log (source 'IIS AspNetCore Module V2') and $LogDir."
}

function Set-JsonValue($obj, [string[]]$path, $value) {
    $node = $obj
    for ($i = 0; $i -lt $path.Length - 1; $i++) {
        $name = $path[$i]
        if ($null -eq $node.PSObject.Properties[$name]) {
            $node | Add-Member -NotePropertyName $name -NotePropertyValue (New-Object PSObject)
        }
        $node = $node.$name
    }
    $leaf = $path[$path.Length - 1]
    if ($null -ne $node.PSObject.Properties[$leaf]) { $node.$leaf = $value }
    else { $node | Add-Member -NotePropertyName $leaf -NotePropertyValue $value }
}

function Save-Json($obj, [string]$path) {
    $json = $obj | ConvertTo-Json -Depth 20
    [IO.File]::WriteAllText($path, $json, (New-Object Text.UTF8Encoding($false)))
}

function Protect-File([string]$path, [string[]]$readers) {
    $grants = @('/grant:r', '*S-1-5-32-544:(F)', '/grant:r', '*S-1-5-18:(F)')   # Administrators, SYSTEM
    foreach ($r in $readers) { $grants += @('/grant:r', "${r}:(R)") }
    & icacls.exe $path /inheritance:r @grants | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "icacls failed on $path" }
}

function Grant-Folder([string]$path, [string]$identity, [string]$rights) {
    & icacls.exe $path /grant "${identity}:(OI)(CI)$rights" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "icacls failed granting $identity on $path" }
}

# ---------------------------------------------------------------------------------------------------------------------
Assert-Administrator
foreach ($p in @('api\XFlow.Crm.Api.dll', 'web\index.html')) {
    if (-not (Test-Path (Join-Path $PackageRoot $p))) { throw "Package incomplete: $p not found next to install.ps1 ($PackageRoot)." }
}
$version = ''
if (Test-Path (Join-Path $PackageRoot 'version.txt')) { $version = (Get-Content (Join-Path $PackageRoot 'version.txt') -TotalCount 1).Trim() }
Write-Host "xFlow AI CRM installer - package $version - domain $Domain - target $InstallRoot"

$tlsModes = @(@($LetsEncryptEmail, $CertificateThumbprint) | Where-Object { $_ }).Count + [int][bool]$SelfSignedCertificate
if ($tlsModes -gt 1) { throw 'Use only one of -LetsEncryptEmail, -CertificateThumbprint, -SelfSignedCertificate.' }

# ---- 1. prerequisites ------------------------------------------------------------------------------------------------
if ($InstallPrerequisites) {
    Write-Step 'Installing IIS features'
    Import-Module ServerManager
    $features = 'Web-Server', 'Web-Default-Doc', 'Web-Static-Content', 'Web-Http-Errors', 'Web-Http-Logging', 'Web-Stat-Compression',
                'Web-Filtering', 'Web-AppInit', 'Web-WebSockets', 'Web-Mgmt-Console', 'Web-Scripting-Tools'
    $r = Install-WindowsFeature -Name $features
    if (-not $r.Success) { throw 'Install-WindowsFeature failed.' }
    $newModules = @($r.FeatureResult).Count -gt 0
    if ($r.RestartNeeded -eq 'Yes') { Write-Note 'Windows asks for a restart after the IIS installation; restart, then run this script again.' }

    $tmp = Join-Path $env:TEMP 'xflow-crm-prereq'
    New-Item -ItemType Directory -Force -Path $tmp | Out-Null

    $dotnetExe = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
    $haveHosting = (Test-Path "$env:ProgramFiles\IIS\Asp.Net Core Module\V2\aspnetcorev2.dll") -and (Test-Path $dotnetExe) -and
        [bool]((& $dotnetExe --list-runtimes) -match '^Microsoft\.AspNetCore\.App 8\.')
    if ($haveHosting) { Write-Step 'ASP.NET Core 8 Hosting Bundle already installed (security updates come with Microsoft Update)' } else {
    Write-Step 'Installing the ASP.NET Core 8 Hosting Bundle'
    $meta = Invoke-RestMethod -UseBasicParsing 'https://builds.dotnet.microsoft.com/dotnet/release-metadata/8.0/releases.json'
    $latest = $meta.releases | Where-Object { $_.'release-version' -eq $meta.'latest-release' } | Select-Object -First 1
    $hb = $latest.'aspnetcore-runtime'.files | Where-Object { $_.name -eq 'dotnet-hosting-win.exe' } | Select-Object -First 1
    if (-not $hb) { throw 'Could not find dotnet-hosting-win.exe in the .NET 8 release metadata.' }
    $hbFile = Join-Path $tmp 'dotnet-hosting-win.exe'
    Invoke-Download $hb.url $hbFile
    $p = Start-Process -FilePath $hbFile -ArgumentList '/install', '/quiet', '/norestart' -Wait -PassThru
    if ($p.ExitCode -notin 0, 3010) { throw "Hosting Bundle setup failed (exit code $($p.ExitCode))." }
    $newModules = $true
    }

    Write-Step 'Installing IIS URL Rewrite and Application Request Routing'
    $msis = @(
        @{ Name = 'URL Rewrite 2.1'; Url = 'https://download.microsoft.com/download/1/2/8/128E2E22-C1B9-44A4-BE2A-5859ED1D4592/rewrite_amd64_en-US.msi'; Check = "$env:windir\System32\inetsrv\rewrite.dll" },
        @{ Name = 'ARR 3.0'; Url = 'https://download.microsoft.com/download/E/9/8/E9849D6A-020E-47E4-9FD0-A023E99B54EB/requestRouter_amd64.msi'; Check = "$env:ProgramFiles\IIS\Application Request Routing\requestRouter.dll" }
    )
    foreach ($m in $msis) {
        if (Test-Path $m.Check) { Write-Ok "$($m.Name) already installed"; continue }
        $file = Join-Path $tmp ([IO.Path]::GetFileName($m.Url))
        Invoke-Download $m.Url $file
        $p = Start-Process msiexec.exe -ArgumentList '/i', "`"$file`"", '/qn', '/norestart' -Wait -PassThru
        if ($p.ExitCode -notin 0, 3010) { throw "$($m.Name) setup failed (exit code $($p.ExitCode))." }
        $newModules = $true
    }
    if ($newModules) {
        # only when something was installed: this restarts every IIS site on the server for a few seconds
        Write-Step 'Restarting IIS to load the new modules'
        & net.exe stop was /y | Out-Null
        & net.exe start w3svc | Out-Null
    } else { Write-Ok 'all prerequisites were already installed' }
}

Write-Step 'Checking prerequisites'
$missing = @()
if (-not (Test-Path "$env:windir\System32\inetsrv\w3wp.exe")) { $missing += 'IIS (Web Server role)' }
if (-not (Test-Path "$env:ProgramFiles\IIS\Asp.Net Core Module\V2\aspnetcorev2.dll")) { $missing += 'ASP.NET Core Module V2 (Hosting Bundle 8)' }
if (-not (Test-Path "$env:windir\System32\inetsrv\rewrite.dll")) { $missing += 'IIS URL Rewrite 2.1' }
if (-not (Test-Path "$env:ProgramFiles\IIS\Application Request Routing\requestRouter.dll")) { $missing += 'IIS Application Request Routing 3.0' }
$dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { $missing += 'dotnet runtime (Hosting Bundle 8)' }
elseif (-not ((& $dotnet --list-runtimes) -match '^Microsoft\.AspNetCore\.App 8\.')) { $missing += 'ASP.NET Core 8 runtime (Hosting Bundle 8)' }
if ($missing.Count -gt 0) { throw ("Missing: " + ($missing -join ', ') + '. Run again with -InstallPrerequisites (needs Internet access) or install them manually.') }
Write-Ok 'IIS, ASP.NET Core 8, URL Rewrite and ARR found'
Import-Module WebAdministration
$hasAppInit = Test-Path "$env:windir\System32\inetsrv\warmup.dll"
if (-not $hasAppInit) { Write-Note 'IIS Application Initialization is not installed: the API starts on the first request after a restart (install feature Web-AppInit to start it with IIS).' }

$firstInstall = -not (Test-Path $AppSettingsPath)
# http or https: an explicit certificate option wins; an upgrade keeps what the site already has; a first install needs one
$hasHttpsBinding = $false
if (Get-Website -Name $WebSite) { $hasHttpsBinding = [bool](Get-WebBinding -Name $WebSite -Protocol https) }
if ($tlsModes -gt 0 -or $hasHttpsBinding) { $scheme = 'https' }
elseif ($AllowHttp) { $scheme = 'http' }
elseif ($firstInstall) { throw 'HTTPS: pass -LetsEncryptEmail <email>, -CertificateThumbprint <thumbprint> or -SelfSignedCertificate (tests). -AllowHttp only for internal tests.' }
else { $scheme = 'http' }
if ($firstInstall) {
    if (-not $ClamAvHost -and -not $AllowUnscannedUploads) {
        throw 'Virus scanning: pass -ClamAvHost <clamd host> (see README) or -AllowUnscannedUploads to accept unscanned uploads explicitly.'
    }
    if (-not $AdminEmail) { $AdminEmail = Read-Host 'First administrator e-mail' }
    if (-not $AdminPassword) {
        $sec = Read-Host 'First administrator password (min. 10 characters, upper/lower case, digit, symbol)' -AsSecureString
        $AdminPassword = [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec))
    }
}

# ---- 2. folders and files --------------------------------------------------------------------------------------------
Write-Step "Copying files to $InstallRoot"
foreach ($d in @($InstallRoot, $ApiDir, $WebDir, $StorageDir, $LogDir, $ConfigDir, $ScriptDir, $ToolsDir)) {
    New-Item -ItemType Directory -Force -Path $d | Out-Null
}
foreach ($pool in @($ApiPool, $WebPool)) {
    if (-not (Test-Path "IIS:\AppPools\$pool")) { New-WebAppPool -Name $pool | Out-Null }
    Set-ItemProperty "IIS:\AppPools\$pool" -Name managedRuntimeVersion -Value ''
}
$offline = Join-Path $ApiDir 'app_offline.htm'
if (-not $firstInstall) {
    # ANCM stops the app while app_offline.htm exists, so the DLLs can be replaced
    Set-Content -Path $offline -Value '<html><body>xFlow AI CRM is being updated. Please try again in a minute.</body></html>' -Encoding ASCII
    Start-Sleep -Seconds 5
}
Invoke-Robocopy (Join-Path $PackageRoot 'api') $ApiDir @('/XF', 'appsettings.Production.json', 'app_offline.htm', 'web.config', '/XD', 'logs')
Invoke-Robocopy (Join-Path $PackageRoot 'web') $WebDir @('/XF', 'web.config')
foreach ($s in @('backup.ps1', 'restore.ps1')) {
    if (Test-Path (Join-Path $PackageRoot $s)) { Copy-Item (Join-Path $PackageRoot $s) (Join-Path $ScriptDir $s) -Force }
}
Write-Ok 'API and web files copied'

# ---- 3. database -----------------------------------------------------------------------------------------------------
$poolIdentity = "IIS APPPOOL\$ApiPool"
# an upgrade keeps the database settings unless SQL parameters are passed again
$sqlParamsGiven = $PSBoundParameters.ContainsKey('SqlConnectionString') -or $PSBoundParameters.ContainsKey('SqlInstance') -or $PSBoundParameters.ContainsKey('DatabaseName')
$configureSql = $firstInstall -or $sqlParamsGiven
$connectionString = ''
if (-not $configureSql) {
    Write-Step 'Database: keeping the existing connection settings (pass -SqlInstance / -SqlConnectionString to change them)'
} elseif ($UseLocalSql) {
    Write-Step "Preparing SQL Server database $DatabaseName on $SqlInstance (Windows authentication)"
    $master = "Server=$SqlInstance;Database=master;Integrated Security=SSPI;Connect Timeout=30"
    try { $ver = [string](Invoke-Sql $master 'SELECT CAST(SERVERPROPERTY(''ProductVersion'') AS NVARCHAR(50)) + N'' '' + CAST(SERVERPROPERTY(''ProductLevel'') AS NVARCHAR(50)) + N'' '' + CAST(SERVERPROPERTY(''Edition'') AS NVARCHAR(100))' -Scalar) }
    catch { throw "Cannot connect to SQL Server '$SqlInstance' with Windows authentication: $($_.Exception.Message)" }
    Write-Ok "SQL Server $ver"
    $sqlMajor = [int]($ver.Split('.')[0])
    if ($sqlMajor -lt 12) { throw "SQL Server 2014 or newer is required ($SqlInstance is version $ver)." }
    if ($sqlMajor -eq 12) {
        Write-Note 'SQL Server 2014: Microsoft support ended on 9 July 2024 (no more security updates). Plan a move to SQL Server 2019/2022.'
        if ($ver -notmatch ' SP3 ') { Write-Note 'Install SQL Server 2014 Service Pack 3 (the last one; adds TLS 1.2 and fixes) before going live.' }
    }
    if ($ver -match 'Express') { Write-Note 'Express edition: at most 10 GB per database (2014-2016 SP1: also 1 GB RAM); watch the database size.' }
    $isAdmin = Invoke-Sql $master 'SELECT IS_SRVROLEMEMBER(''sysadmin'')' -Scalar
    if ($isAdmin -ne 1) { throw "The current Windows user must be sysadmin on $SqlInstance to create the database and logins." }
    $dbq = $DatabaseName.Replace(']', ']]')
    $created = Invoke-Sql $master "IF DB_ID(N'$($DatabaseName.Replace("'", "''"))') IS NULL BEGIN CREATE DATABASE [$dbq]; SELECT 1; END ELSE SELECT 0;" -Scalar
    if ($created -eq 1) {
        Invoke-Sql $master "ALTER DATABASE [$dbq] SET RECOVERY FULL; ALTER DATABASE [$dbq] SET READ_COMMITTED_SNAPSHOT ON WITH ROLLBACK IMMEDIATE;"
        Write-Ok "database $DatabaseName created (FULL recovery, read committed snapshot)"
    } else { Write-Ok "database $DatabaseName exists" }
    $logins = @(
        @{ Login = $poolIdentity; Roles = @('db_owner') },          # the API runs the migrations at start-up
        @{ Login = 'NT AUTHORITY\SYSTEM'; Roles = @('db_backupoperator') }   # scheduled backup tasks run as SYSTEM
    )
    foreach ($l in $logins) {
        $ln = $l.Login.Replace(']', ']]'); $lq = $l.Login.Replace("'", "''")
        $sql = "IF SUSER_ID(N'$lq') IS NULL CREATE LOGIN [$ln] FROM WINDOWS; USE [$dbq]; IF USER_ID(N'$lq') IS NULL CREATE USER [$ln] FOR LOGIN [$ln];"
        foreach ($role in $l.Roles) { $sql += " ALTER ROLE [$role] ADD MEMBER [$ln];" }
        Invoke-Sql $master $sql
        Write-Ok "login $($l.Login): $($l.Roles -join ', ') on $DatabaseName"
    }
    # Same machine: SQL Server 2014 without TLS 1.2 updates cannot negotiate an encrypted session with .NET 8 on a hardened Windows,
    # so the local connection to 2014 is not encrypted (it never leaves the server). Newer versions keep Encrypt=true.
    $encrypt = if ($sqlMajor -le 12) { 'false' } else { 'true' }
    $connectionString = "Server=$SqlInstance;Database=$DatabaseName;Integrated Security=true;Encrypt=$encrypt;TrustServerCertificate=true"
} else {
    Write-Step 'Using the SQL Server connection string given with -SqlConnectionString (database setup skipped)'
    $connectionString = $SqlConnectionString
}

# ---- 4. configuration ------------------------------------------------------------------------------------------------
Write-Step 'Writing configuration'
if ($firstInstall) {
    $cfg = New-Object PSObject
    Set-JsonValue $cfg @('ConnectionStrings', 'Crm') $connectionString
    Set-JsonValue $cfg @('Database', 'MigrateOnStartup') $true
    Set-JsonValue $cfg @('Database', 'CreateIfMissing') ([bool]$CreateDatabaseIfMissing)
    Set-JsonValue $cfg @('Jwt', 'SigningKey') (New-Secret 48)
    Set-JsonValue $cfg @('Security', 'DataEncryptionKey') (New-Secret 48)
    Set-JsonValue $cfg @('Bootstrap', 'AdminEmail') $AdminEmail
    Set-JsonValue $cfg @('Bootstrap', 'AdminPassword') $AdminPassword
    Set-JsonValue $cfg @('Bootstrap', 'AdminName') $AdminName
    Set-JsonValue $cfg @('Workers', 'Enabled') $true
    Set-JsonValue $cfg @('Swagger', 'Enabled') $false
    Set-JsonValue $cfg @('Storage', 'RootPath') $StorageDir
} else {
    $cfg = Get-Content $AppSettingsPath -Raw | ConvertFrom-Json
    Write-Ok 'existing appsettings.Production.json kept (secrets unchanged)'
    if ($sqlParamsGiven) { Set-JsonValue $cfg @('ConnectionStrings', 'Crm') $connectionString }
}
Set-JsonValue $cfg @('Cors', 'Origins') @("${scheme}://$Domain")
Set-JsonValue $cfg @('Auth', 'RefreshCookie', 'Secure') ($scheme -eq 'https')
if ($PSBoundParameters.ContainsKey('ClamAvHost') -or $firstInstall) {
    Set-JsonValue $cfg @('Storage', 'ClamAv', 'Host') $ClamAvHost
    Set-JsonValue $cfg @('Storage', 'ClamAv', 'Port') $ClamAvPort
}
if ($PSBoundParameters.ContainsKey('AllowUnscannedUploads') -or $firstInstall) {
    Set-JsonValue $cfg @('Storage', 'AllowUnscannedUploads') ([bool]$AllowUnscannedUploads)
}
Save-Json $cfg $AppSettingsPath
Protect-File $AppSettingsPath @($poolIdentity)
Write-Ok "$AppSettingsPath (readable by Administrators, SYSTEM and $poolIdentity only)"

$appInitXml = ''
if ($hasAppInit) { $appInitXml = '      <applicationInitialization doAppInitAfterRestart="true"><add initializationPage="/health" /></applicationInitialization>' }
$apiWebConfig = @"
<?xml version="1.0" encoding="utf-8"?>
<!-- generated by install.ps1: settings and secrets live in appsettings.Production.json -->
<configuration>
  <location path="." inheritInChildApplications="false">
    <system.webServer>
      <handlers>
        <add name="aspNetCore" path="*" verb="*" modules="AspNetCoreModuleV2" resourceType="Unspecified" />
      </handlers>
      <aspNetCore processPath="dotnet" arguments=".\XFlow.Crm.Api.dll" hostingModel="inprocess"
                  startupTimeLimit="$StartupTimeoutSeconds" shutdownTimeLimit="30"
                  stdoutLogEnabled="false" stdoutLogFile="$LogDir\api-stdout">
        <environmentVariables>
          <environmentVariable name="ASPNETCORE_ENVIRONMENT" value="Production" />
          <environmentVariable name="ASPNETCORE_FORWARDEDHEADERS_ENABLED" value="true" />
        </environmentVariables>
      </aspNetCore>
      <security>
        <requestFiltering removeServerHeader="true">
          <requestLimits maxAllowedContentLength="62914560" />
        </requestFiltering>
      </security>
      <httpProtocol><customHeaders><remove name="X-Powered-By" /></customHeaders></httpProtocol>
      <!-- API status codes and bodies (JSON errors, empty 404) go to the client as they are, never IIS error pages -->
      <httpErrors existingResponse="PassThrough" />
$appInitXml
    </system.webServer>
  </location>
</configuration>
"@
[IO.File]::WriteAllText((Join-Path $ApiDir 'web.config'), $apiWebConfig, (New-Object Text.UTF8Encoding($false)))

$hsts = ''
$httpsRedirect = ''
$forwardedProto = 'http'
if ($scheme -eq 'https') {
    $forwardedProto = 'https'
    $hsts = '<add name="Strict-Transport-Security" value="max-age=31536000" />'
    $httpsRedirect = @'
        <rule name="HTTP to HTTPS" stopProcessing="true">
          <match url="(.*)" />
          <conditions>
            <add input="{HTTPS}" pattern="off" />
            <add input="{REQUEST_URI}" pattern="^/\.well-known/acme-challenge/" negate="true" />
          </conditions>
          <action type="Redirect" url="https://{HTTP_HOST}/{R:1}" redirectType="Permanent" />
        </rule>
'@
}
$csp = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; font-src 'self' data:; connect-src 'self'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'; object-src 'none'"
$webWebConfig = @"
<?xml version="1.0" encoding="utf-8"?>
<!-- generated by install.ps1: React app + reverse proxy of /api and /health to the API site (127.0.0.1:$ApiPort) -->
<configuration>
  <system.webServer>
    <rewrite>
      <rules>
$httpsRedirect
        <rule name="API proxy" stopProcessing="true">
          <match url="^(api/.*|health)$" />
          <serverVariables>
            <set name="HTTP_X_FORWARDED_PROTO" value="$forwardedProto" />
          </serverVariables>
          <action type="Rewrite" url="http://127.0.0.1:$ApiPort/{R:0}" appendQueryString="true" />
        </rule>
        <rule name="SPA fallback" stopProcessing="true">
          <match url=".*" />
          <conditions logicalGrouping="MatchAll">
            <add input="{REQUEST_FILENAME}" matchType="IsFile" negate="true" />
            <add input="{REQUEST_FILENAME}" matchType="IsDirectory" negate="true" />
            <add input="{REQUEST_URI}" pattern="^/\.well-known/" negate="true" />
          </conditions>
          <action type="Rewrite" url="/index.html" />
        </rule>
      </rules>
    </rewrite>
    <httpErrors existingResponse="PassThrough" />
    <security>
      <requestFiltering removeServerHeader="true">
        <requestLimits maxAllowedContentLength="62914560" />
        <hiddenSegments><add segment=".git" /></hiddenSegments>
      </requestFiltering>
    </security>
    <staticContent>
      <remove fileExtension=".webmanifest" /><mimeMap fileExtension=".webmanifest" mimeType="application/manifest+json" />
      <remove fileExtension=".woff2" /><mimeMap fileExtension=".woff2" mimeType="font/woff2" />
      <remove fileExtension=".mjs" /><mimeMap fileExtension=".mjs" mimeType="text/javascript" />
      <remove fileExtension=".json" /><mimeMap fileExtension=".json" mimeType="application/json" />
    </staticContent>
    <httpProtocol>
      <customHeaders>
        <remove name="X-Powered-By" />
        <add name="X-Content-Type-Options" value="nosniff" />
        <add name="X-Frame-Options" value="DENY" />
        <add name="Referrer-Policy" value="strict-origin-when-cross-origin" />
        <add name="Permissions-Policy" value="camera=(), microphone=(), geolocation=(), payment=()" />
        <add name="Cross-Origin-Opener-Policy" value="same-origin" />
        <add name="Content-Security-Policy" value="$csp" />
        $hsts
      </customHeaders>
    </httpProtocol>
  </system.webServer>
  <location path="assets">
    <system.webServer>
      <staticContent><clientCache cacheControlMode="UseMaxAge" cacheControlMaxAge="365.00:00:00" cacheControlCustom="public, immutable" /></staticContent>
    </system.webServer>
  </location>
  <location path="index.html">
    <system.webServer>
      <staticContent><clientCache cacheControlMode="DisableCache" /></staticContent>
    </system.webServer>
  </location>
</configuration>
"@
[IO.File]::WriteAllText((Join-Path $WebDir 'web.config'), $webWebConfig, (New-Object Text.UTF8Encoding($false)))
Write-Ok 'web.config files written'

# ---- 5. IIS ----------------------------------------------------------------------------------------------------------
Write-Step 'Configuring IIS'
$ap = "IIS:\AppPools\$ApiPool"
Set-ItemProperty $ap -Name startMode -Value 'AlwaysRunning'
Set-ItemProperty $ap -Name processModel.idleTimeout -Value ([TimeSpan]::Zero)
Set-ItemProperty $ap -Name processModel.loadUserProfile -Value $true
Set-ItemProperty $ap -Name recycling.periodicRestart.time -Value ([TimeSpan]::Zero)
Set-ItemProperty $ap -Name recycling.disallowOverlappingRotation -Value $true   # background workers must never run twice
Set-ItemProperty "IIS:\AppPools\$WebPool" -Name processModel.idleTimeout -Value ([TimeSpan]::FromMinutes(60))

function Get-NextSiteId { return (@(Get-ChildItem IIS:\Sites | ForEach-Object { $_.id }) + 0 | Measure-Object -Maximum).Maximum + 1 }
if (-not (Get-Website -Name $ApiSite)) {
    New-Website -Name $ApiSite -Id (Get-NextSiteId) -PhysicalPath $ApiDir -ApplicationPool $ApiPool -IPAddress '127.0.0.1' -Port $ApiPort | Out-Null
} else { Set-ItemProperty "IIS:\Sites\$ApiSite" -Name physicalPath -Value $ApiDir }
if ($hasAppInit) { Set-ItemProperty "IIS:\Sites\$ApiSite" -Name applicationDefaults.preloadEnabled -Value $true }
if (-not (Get-Website -Name $WebSite)) {
    New-Website -Name $WebSite -Id (Get-NextSiteId) -PhysicalPath $WebDir -ApplicationPool $WebPool -IPAddress '*' -Port 80 -HostHeader $Domain | Out-Null
} else { Set-ItemProperty "IIS:\Sites\$WebSite" -Name physicalPath -Value $WebDir }
if (-not (Get-WebBinding -Name $WebSite -Protocol http -HostHeader $Domain)) {
    New-WebBinding -Name $WebSite -Protocol http -IPAddress '*' -Port 80 -HostHeader $Domain
}
# static files are read with the pool identity (not IUSR)
Set-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Location $WebSite -Filter 'system.webServer/security/authentication/anonymousAuthentication' -Name userName -Value ''

# ARR reverse proxy (server level): keep the Host header, do not buffer (AI answers stream as Server-Sent Events), 5 min timeout
$apphost = 'MACHINE/WEBROOT/APPHOST'
Set-WebConfigurationProperty -PSPath $apphost -Filter 'system.webServer/proxy' -Name enabled -Value $true
Set-WebConfigurationProperty -PSPath $apphost -Filter 'system.webServer/proxy' -Name preserveHostHeader -Value $true
Set-WebConfigurationProperty -PSPath $apphost -Filter 'system.webServer/proxy' -Name reverseRewriteHostInResponseHeaders -Value $false
Set-WebConfigurationProperty -PSPath $apphost -Filter 'system.webServer/proxy' -Name timeout -Value ([TimeSpan]::FromMinutes(5))
Set-WebConfigurationProperty -PSPath $apphost -Filter 'system.webServer/proxy' -Name responseBufferLimit -Value 0
Set-WebConfigurationProperty -PSPath $apphost -Filter 'system.webServer/proxy' -Name xForwardedForHeaderName -Value 'X-Forwarded-For'
Set-WebConfigurationProperty -PSPath $apphost -Filter 'system.webServer/proxy' -Name includePortInXForwardedFor -Value $false
$allowed = Get-WebConfigurationProperty -PSPath $apphost -Filter 'system.webServer/rewrite/allowedServerVariables' -Name collection
if (-not ($allowed | Where-Object { $_.name -eq 'HTTP_X_FORWARDED_PROTO' })) {
    Add-WebConfigurationProperty -PSPath $apphost -Filter 'system.webServer/rewrite/allowedServerVariables' -Name '.' -Value @{ name = 'HTTP_X_FORWARDED_PROTO' }
}

Grant-Folder $ApiDir $poolIdentity 'RX'
Grant-Folder $StorageDir $poolIdentity 'M'
Grant-Folder $LogDir $poolIdentity 'M'
Grant-Folder $WebDir "IIS APPPOOL\$WebPool" 'RX'
Write-Ok "sites $ApiSite (127.0.0.1:$ApiPort) and $WebSite (${Domain}) configured"

foreach ($rule in @(@{ Name = 'xFlow CRM HTTP'; Port = 80 }, @{ Name = 'xFlow CRM HTTPS'; Port = 443 })) {
    if (-not (Get-NetFirewallRule -DisplayName $rule.Name -ErrorAction SilentlyContinue)) {
        New-NetFirewallRule -DisplayName $rule.Name -Direction Inbound -Protocol TCP -LocalPort $rule.Port -Action Allow | Out-Null
    }
}

# ---- 6. start and wait for the API -----------------------------------------------------------------------------------
Write-Step 'Starting the API (database migrations run on start-up; the first start can take a few minutes)'
if (Test-Path $offline) { Remove-Item $offline -Force }
foreach ($pool in @($ApiPool, $WebPool)) {
    if ((Get-WebAppPoolState -Name $pool).Value -ne 'Started') { Start-WebAppPool -Name $pool } else { Restart-WebAppPool -Name $pool }
}
foreach ($site in @($ApiSite, $WebSite)) { if ((Get-WebsiteState -Name $site).Value -ne 'Started') { Start-Website -Name $site } }
$health = Wait-Http "http://127.0.0.1:$ApiPort/health" '' $StartupTimeoutSeconds
Write-Ok "API: $health"

if ($firstInstall) {
    # the administrator exists now: drop the password from the configuration
    $cfg = Get-Content $AppSettingsPath -Raw | ConvertFrom-Json
    Set-JsonValue $cfg @('Bootstrap', 'AdminPassword') ''
    Save-Json $cfg $AppSettingsPath
    Protect-File $AppSettingsPath @($poolIdentity)
    Write-Ok 'bootstrap password removed from appsettings.Production.json'
}

# ---- 7. HTTPS --------------------------------------------------------------------------------------------------------
if ($tlsModes -gt 0) { Write-Step 'Configuring HTTPS' }
if ($SelfSignedCertificate) {
    $cert = Get-ChildItem Cert:\LocalMachine\My | Where-Object { $_.Subject -eq "CN=$Domain" -and $_.NotAfter -gt (Get-Date).AddDays(30) } | Select-Object -First 1
    if (-not $cert) { $cert = New-SelfSignedCertificate -DnsName $Domain -CertStoreLocation 'Cert:\LocalMachine\My' -NotAfter (Get-Date).AddYears(2) }
    $CertificateThumbprint = $cert.Thumbprint
    Write-Note "self-signed certificate $CertificateThumbprint (tests only: browsers will warn)"
}
if ($CertificateThumbprint) {
    $CertificateThumbprint = $CertificateThumbprint -replace '\s', ''
    if (-not (Test-Path "Cert:\LocalMachine\My\$CertificateThumbprint")) { throw "Certificate $CertificateThumbprint not found in LocalMachine\My." }
    if (-not (Get-WebBinding -Name $WebSite -Protocol https -HostHeader $Domain)) {
        New-WebBinding -Name $WebSite -Protocol https -IPAddress '*' -Port 443 -HostHeader $Domain -SslFlags 1
    }
    $binding = Get-WebBinding -Name $WebSite -Protocol https -HostHeader $Domain
    $binding.AddSslCertificate($CertificateThumbprint, 'My')
    Write-Ok "https://$Domain bound to certificate $CertificateThumbprint"
}
if ($LetsEncryptEmail) {
    $wacs = Join-Path $ToolsDir 'win-acme\wacs.exe'
    if (-not (Test-Path $wacs)) {
        $rel = Invoke-RestMethod -UseBasicParsing 'https://api.github.com/repos/win-acme/win-acme/releases/latest' -Headers @{ 'User-Agent' = 'xflow-crm-installer' }
        $asset = $rel.assets | Where-Object { $_.name -match 'x64\.trimmed\.zip$' } | Select-Object -First 1
        if (-not $asset) { $asset = $rel.assets | Where-Object { $_.name -match 'x64\.pluggable\.zip$' } | Select-Object -First 1 }
        if (-not $asset) { throw 'Could not find the win-acme x64 download on GitHub.' }
        $zip = Join-Path $env:TEMP $asset.name
        Invoke-Download $asset.browser_download_url $zip
        Expand-Archive -Path $zip -DestinationPath (Join-Path $ToolsDir 'win-acme') -Force
    }
    $siteId = (Get-Website -Name $WebSite).id
    Write-Host "    requesting a Let's Encrypt certificate for $Domain (DNS must point to this server, port 80 open)"
    & $wacs --source iis --siteid $siteId --host $Domain --installation iis --installationsiteid $siteId `
        --emailaddress $LetsEncryptEmail --accepttos --closeonfinish
    if ($LASTEXITCODE -ne 0) { throw "win-acme failed (exit code $LASTEXITCODE). Check that $Domain resolves to this server and port 80 is reachable from the Internet." }
    Write-Ok "Let's Encrypt certificate installed; win-acme created a scheduled task that renews it"
}

$probeScheme = 'http'; $probePort = 80
if (Get-WebBinding -Name $WebSite -Protocol https -HostHeader $Domain) { $probeScheme = 'https'; $probePort = 443 }
if ($probeScheme -eq 'http') {
    $webHealth = Wait-Http "http://127.0.0.1/health" $Domain 120
    Write-Ok "through IIS + ARR (http): $webHealth"
} else {
    Write-Ok "check from a browser: https://$Domain/health"
}

# ---- 8. backups ------------------------------------------------------------------------------------------------------
$backupCfgExists = Test-Path (Join-Path $ConfigDir 'backup.json')
if (-not $configureSql -and $backupCfgExists) {
    Write-Step 'Backups: existing schedule and settings kept (scripts updated)'
} elseif (-not $SkipBackupTasks -and $UseLocalSql) {
    Write-Step "Scheduling backups to $BackupDirectory"
    foreach ($sub in @('', 'db', 'storage')) { New-Item -ItemType Directory -Force -Path (Join-Path $BackupDirectory $sub) | Out-Null }
    $master = "Server=$SqlInstance;Database=master;Integrated Security=SSPI;Connect Timeout=30"
    $svc = Invoke-Sql $master "SELECT TOP 1 service_account FROM sys.dm_server_services WHERE servicename LIKE N'SQL Server (%'" -Scalar
    if ($svc) { Grant-Folder (Join-Path $BackupDirectory 'db') $svc 'M'; Write-Ok "SQL Server service account $svc may write to $(Join-Path $BackupDirectory 'db')" }
    $backupCfg = New-Object PSObject
    Set-JsonValue $backupCfg @('ConnectionString') "Server=$SqlInstance;Database=master;Integrated Security=SSPI;Connect Timeout=30"
    Set-JsonValue $backupCfg @('Database') $DatabaseName
    Set-JsonValue $backupCfg @('BackupDirectory') $BackupDirectory
    Set-JsonValue $backupCfg @('StorageDirectory') $StorageDir
    Set-JsonValue $backupCfg @('LogFile') (Join-Path $LogDir 'backup.log')
    Set-JsonValue $backupCfg @('RetentionDays') ([pscustomobject]@{ full = 14; diff = 7; log = 7; storage = 14 })
    $backupCfgPath = Join-Path $ConfigDir 'backup.json'
    if (-not (Test-Path $backupCfgPath)) { Save-Json $backupCfg $backupCfgPath }
    $ps = "$env:windir\System32\WindowsPowerShell\v1.0\powershell.exe"
    $script = Join-Path $ScriptDir 'backup.ps1'
    $tasks = @(
        @{ Name = 'xFlow CRM - full backup'; Type = 'full'; Trigger = (New-ScheduledTaskTrigger -Daily -At '01:00') },
        @{ Name = 'xFlow CRM - differential backup'; Type = 'diff'; Trigger = (New-ScheduledTaskTrigger -Once -At '00:30' -RepetitionInterval (New-TimeSpan -Hours 6) -RepetitionDuration (New-TimeSpan -Days 3650)) },
        @{ Name = 'xFlow CRM - log backup'; Type = 'log'; Trigger = (New-ScheduledTaskTrigger -Once -At '00:05' -RepetitionInterval (New-TimeSpan -Minutes 15) -RepetitionDuration (New-TimeSpan -Days 3650)) },
        @{ Name = 'xFlow CRM - file storage backup'; Type = 'storage'; Trigger = (New-ScheduledTaskTrigger -Daily -At '01:30') },
        @{ Name = 'xFlow CRM - backup cleanup'; Type = 'prune'; Trigger = (New-ScheduledTaskTrigger -Daily -At '02:30') }
    )
    $principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
    $settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Hours 6)
    foreach ($t in $tasks) {
        $action = New-ScheduledTaskAction -Execute $ps -Argument "-NoProfile -ExecutionPolicy Bypass -File `"$script`" -Type $($t.Type) -ConfigPath `"$backupCfgPath`""
        Register-ScheduledTask -TaskName $t.Name -TaskPath '\xFlow CRM\' -Action $action -Trigger $t.Trigger -Principal $principal -Settings $settings -Force | Out-Null
    }
    Write-Ok 'tasks: full 01:00 daily, differential every 6 h, log every 15 min, file storage 01:30, cleanup 02:30 (Task Scheduler > xFlow CRM)'
    if ($firstInstall) {
        Write-Host '    taking a first full backup now'
        & $ps -NoProfile -ExecutionPolicy Bypass -File $script -Type full -ConfigPath $backupCfgPath
        if ($LASTEXITCODE -ne 0) { Write-Note "first full backup failed: see $(Join-Path $LogDir 'backup.log')" }
    }
} elseif (-not $UseLocalSql) {
    Write-Note 'remote SQL Server: schedule backups on the SQL Server itself (SQL Server Agent), see README section "Sao luu".'
}

# ---- done ------------------------------------------------------------------------------------------------------------
Write-Host ''
Write-Host 'xFlow AI CRM is installed.' -ForegroundColor Green
Write-Host "  URL           : ${scheme}://$Domain"
Write-Host "  Files         : $InstallRoot (api, web, storage, logs, backups)"
Write-Host "  Configuration : $AppSettingsPath"
Write-Host '  IMPORTANT     : keep a copy of Security:DataEncryptionKey from that file in a password vault;'
Write-Host '                  without it a restored database cannot decrypt stored provider passwords.'
if ($firstInstall) { Write-Host "  Sign in as    : $AdminEmail (change the password after the first login)" }
