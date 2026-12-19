<#
.SYNOPSIS
  Restores an xFlow AI CRM database from the backups written by backup.ps1 (run as an administrator who is sysadmin).

.DESCRIPTION
  Restores the newest full backup, the newest differential taken after it and the log backups after that, in order,
  optionally stopping at a point in time (-StopAt, server local time).

  By default the backup is restored as a NEW database (<db>_restored) so it can be checked without touching the live one.
  To overwrite the live database pass -TargetDatabase <live name> -Replace: the API application pool is stopped during the
  restore and started again afterwards. Restore the matching storage zip as well, and keep the same appsettings.Production.json
  (Security:DataEncryptionKey) or stored provider passwords cannot be decrypted.

.EXAMPLE
  .\restore.ps1                                                # test restore into XFlowCrm_restored
  .\restore.ps1 -StopAt '2026-12-19 09:12:00'                  # point in time, into XFlowCrm_restored
  .\restore.ps1 -TargetDatabase XFlowCrm -Replace -StopAt '2026-12-19 09:12:00'
#>
[CmdletBinding()]
param(
    [string]$ConfigPath = 'C:\xflow-crm\config\backup.json',
    [string]$TargetDatabase = '',
    [string]$StopAt = '',
    [switch]$Replace,
    [switch]$DropAfterCheck,
    [string]$ApiAppPool = 'xflow-crm-api'
)
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$cfg = Get-Content $ConfigPath -Raw | ConvertFrom-Json
$db = [string]$cfg.Database
if (-not $TargetDatabase) { $TargetDatabase = "${db}_restored" }
$isLive = $TargetDatabase -eq $db
$stopUtc = $null
if ($StopAt) { $stopUtc = ([datetime]::Parse($StopAt)).ToUniversalTime() }

function Invoke-Sql([string]$sql, [switch]$Scalar, [switch]$Table) {
    $conn = New-Object System.Data.SqlClient.SqlConnection ([string]$cfg.ConnectionString)
    try {
        $conn.Open()
        $cmd = $conn.CreateCommand(); $cmd.CommandText = $sql; $cmd.CommandTimeout = 0
        if ($Scalar) { return $cmd.ExecuteScalar() }
        if ($Table) { $t = New-Object System.Data.DataTable; $t.Load($cmd.ExecuteReader()); return ,$t }
        [void]$cmd.ExecuteNonQuery()
    } finally { $conn.Dispose() }
}

function Get-Backups([string]$kind) {
    $dir = Join-Path (Join-Path ([string]$cfg.BackupDirectory) 'db') $kind
    if (-not (Test-Path $dir)) { return @() }
    $list = @()
    foreach ($f in Get-ChildItem -Path $dir -File) {
        if ($f.Name -match '_(\d{8}T\d{6})Z\.(bak|trn)$') {
            $t = [datetime]::ParseExact($Matches[1], 'yyyyMMddTHHmmss', [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::AssumeUniversal -bor [Globalization.DateTimeStyles]::AdjustToUniversal)
            $list += [pscustomobject]@{ Path = $f.FullName; Time = $t }
        }
    }
    return @($list | Sort-Object Time)
}

$fulls = @(Get-Backups 'full' | Where-Object { -not $stopUtc -or $_.Time -le $stopUtc })
if ($fulls.Count -eq 0) { throw 'No full backup found (before -StopAt).' }
$full = $fulls[$fulls.Count - 1]
$diffs = @(Get-Backups 'diff' | Where-Object { $_.Time -gt $full.Time -and (-not $stopUtc -or $_.Time -le $stopUtc) })
$base = $full
$chain = @($full)
if ($diffs.Count -gt 0) { $base = $diffs[$diffs.Count - 1]; $chain += $base }
$logs = @()
foreach ($l in (Get-Backups 'log' | Where-Object { $_.Time -gt $base.Time })) {
    $logs += $l
    if ($stopUtc -and $l.Time -ge $stopUtc) { break }   # this log contains the stop point
}
Write-Host "Restoring into [$TargetDatabase]:"
foreach ($c in ($chain + $logs)) { Write-Host "  $($c.Path)" }

$exists = (Invoke-Sql "SELECT COUNT(*) FROM sys.databases WHERE name = N'$($TargetDatabase.Replace("'", "''"))'" -Scalar) -gt 0
if ($exists -and -not $Replace) { throw "Database [$TargetDatabase] exists. Pass -Replace to overwrite it." }

$tq = $TargetDatabase.Replace(']', ']]')
$moves = ''
if (-not $isLive) {
    $dataDir = [string](Invoke-Sql "SELECT CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS NVARCHAR(400))" -Scalar)
    $logDir = [string](Invoke-Sql "SELECT CAST(SERVERPROPERTY('InstanceDefaultLogPath') AS NVARCHAR(400))" -Scalar)
    $files = Invoke-Sql "RESTORE FILELISTONLY FROM DISK = N'$($full.Path.Replace("'", "''"))'" -Table
    $parts = @()
    foreach ($r in $files.Rows) {
        $dirFor = $dataDir; $suffix = '.mdf'
        if ($r.Type -eq 'L') { $dirFor = $logDir; $suffix = '.ldf' }
        elseif ($r.FileId -ne 1) { $suffix = '.ndf' }
        $target = Join-Path $dirFor ("{0}_{1}{2}" -f $TargetDatabase, $r.LogicalName, $suffix)
        $parts += "MOVE N'$($r.LogicalName.Replace("'", "''"))' TO N'$($target.Replace("'", "''"))'"
    }
    $moves = ', ' + ($parts -join ', ')
}

$poolStopped = $false
try {
    if ($isLive) {
        Import-Module WebAdministration
        if ((Get-WebAppPoolState -Name $ApiAppPool).Value -eq 'Started') { Stop-WebAppPool -Name $ApiAppPool; $poolStopped = $true; Start-Sleep -Seconds 5 }
        Invoke-Sql "ALTER DATABASE [$tq] SET SINGLE_USER WITH ROLLBACK IMMEDIATE"
    }
    $replaceOpt = ''; if ($Replace) { $replaceOpt = ', REPLACE' }
    Invoke-Sql "RESTORE DATABASE [$tq] FROM DISK = N'$($full.Path.Replace("'", "''"))' WITH NORECOVERY, CHECKSUM$replaceOpt$moves"
    if ($chain.Count -gt 1) { Invoke-Sql "RESTORE DATABASE [$tq] FROM DISK = N'$($chain[1].Path.Replace("'", "''"))' WITH NORECOVERY, CHECKSUM" }
    $stopOpt = ''
    if ($stopUtc) { $stopOpt = ", STOPAT = N'" + ([datetime]::Parse($StopAt)).ToString('yyyy-MM-ddTHH:mm:ss') + "'" }
    foreach ($l in $logs) { Invoke-Sql "RESTORE LOG [$tq] FROM DISK = N'$($l.Path.Replace("'", "''"))' WITH NORECOVERY, CHECKSUM$stopOpt" }
    Invoke-Sql "RESTORE DATABASE [$tq] WITH RECOVERY"
    if ($isLive) { Invoke-Sql "ALTER DATABASE [$tq] SET MULTI_USER" }
    Write-Host "Restored [$TargetDatabase]." -ForegroundColor Green
    $check = Invoke-Sql "DBCC CHECKDB([$tq]) WITH NO_INFOMSGS; SELECT COUNT(*) FROM [$tq].sys.tables" -Scalar
    Write-Host "DBCC CHECKDB passed; $check tables."
    if ($DropAfterCheck -and -not $isLive) { Invoke-Sql "DROP DATABASE [$tq]"; Write-Host "Test database [$TargetDatabase] dropped." }
} finally {
    if ($poolStopped) { Start-WebAppPool -Name $ApiAppPool }
}
