<#
.SYNOPSIS
  xFlow AI CRM backups on Windows (run by the scheduled tasks that install.ps1 creates, or by hand).

.DESCRIPTION
  -Type full | diff | log | storage | prune
    full    : BACKUP DATABASE ... WITH CHECKSUM (+ COMPRESSION except on Express)
    diff    : differential (a full backup is taken instead when none exists yet)
    log     : transaction log (skipped with a warning in SIMPLE recovery; a full backup is taken first when none exists)
    storage : zip of the uploaded files folder
    prune   : deletes backups older than the retention in backup.json (the newest full backup is always kept)

  Files: <BackupDirectory>\db\{full,diff,log}\<db>_<type>_<yyyyMMddTHHmmssZ>.{bak,trn} and <BackupDirectory>\storage\storage_<time>.zip
  The SQL Server service account writes the database backups, so <BackupDirectory>\db must be writable by it (install.ps1 grants this).
  Exit code 0 = success, 1 = failure (visible in Task Scheduler history); every run is appended to the log file in backup.json.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][ValidateSet('full', 'diff', 'log', 'storage', 'prune')][string]$Type,
    [string]$ConfigPath = 'C:\xflow-crm\config\backup.json'
)
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$cfg = Get-Content $ConfigPath -Raw | ConvertFrom-Json
$db = [string]$cfg.Database
$root = [string]$cfg.BackupDirectory
$logFile = [string]$cfg.LogFile

function Write-Log([string]$level, [string]$text) {
    $line = '{0:yyyy-MM-dd HH:mm:ss} [{1}] {2,-7} {3}' -f (Get-Date), $level, $Type, $text
    Write-Host $line
    if ($logFile) { Add-Content -Path $logFile -Value $line -Encoding UTF8 }
}

function Invoke-Sql([string]$sql, [switch]$Scalar) {
    $conn = New-Object System.Data.SqlClient.SqlConnection ([string]$cfg.ConnectionString)
    try {
        $conn.Open()
        $cmd = $conn.CreateCommand()
        $cmd.CommandText = $sql
        $cmd.CommandTimeout = 0
        if ($Scalar) { return $cmd.ExecuteScalar() }
        [void]$cmd.ExecuteNonQuery()
    } finally { $conn.Dispose() }
}

function Get-BackupFiles([string]$kind) {
    $dir = Join-Path (Join-Path $root 'db') $kind
    if (-not (Test-Path $dir)) { return @() }
    return @(Get-ChildItem -Path $dir -File | Where-Object { $_.Name -match '_(\d{8}T\d{6})Z\.(bak|trn)$' } | Sort-Object Name)
}

function Invoke-Backup([string]$kind) {
    $dir = Join-Path (Join-Path $root 'db') $kind
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $stamp = (Get-Date).ToUniversalTime().ToString('yyyyMMddTHHmmss') + 'Z'
    $ext = 'bak'; if ($kind -eq 'log') { $ext = 'trn' }
    $file = Join-Path $dir ("{0}_{1}_{2}.{3}" -f $db, $kind, $stamp, $ext)
    $express = (Invoke-Sql "SELECT CAST(SERVERPROPERTY('EngineEdition') AS INT)" -Scalar) -eq 4
    $with = @('CHECKSUM', 'INIT', "NAME = N'$db $kind $stamp'")
    if (-not $express) { $with += 'COMPRESSION' }
    if ($kind -eq 'diff') { $with += 'DIFFERENTIAL' }
    $dbq = $db.Replace(']', ']]'); $fq = $file.Replace("'", "''")
    if ($kind -eq 'log') { $sql = "BACKUP LOG [$dbq] TO DISK = N'$fq' WITH " + ($with -join ', ') }
    else { $sql = "BACKUP DATABASE [$dbq] TO DISK = N'$fq' WITH " + ($with -join ', ') }
    $sw = [Diagnostics.Stopwatch]::StartNew()
    Invoke-Sql $sql
    $size = (Get-Item $file).Length / 1MB
    Write-Log 'OK' ("{0} ({1:N1} MB, {2:N0} s)" -f $file, $size, $sw.Elapsed.TotalSeconds)
}

try {
    switch ($Type) {
        'full' { Invoke-Backup 'full' }
        'diff' {
            if (@(Get-BackupFiles 'full').Count -eq 0) { Write-Log 'INFO' 'no full backup yet: taking a full backup instead'; Invoke-Backup 'full' }
            else { Invoke-Backup 'diff' }
        }
        'log' {
            $model = Invoke-Sql "SELECT recovery_model_desc FROM sys.databases WHERE name = N'$($db.Replace("'", "''"))'" -Scalar
            if ($model -ne 'FULL') { Write-Log 'WARN' "recovery model is '$model': log backups need FULL (ALTER DATABASE [$db] SET RECOVERY FULL, then a full backup)"; exit 0 }
            if (@(Get-BackupFiles 'full').Count -eq 0) { Write-Log 'INFO' 'no full backup yet: taking a full backup first'; Invoke-Backup 'full' }
            Invoke-Backup 'log'
        }
        'storage' {
            $src = [string]$cfg.StorageDirectory
            $dir = Join-Path $root 'storage'
            New-Item -ItemType Directory -Force -Path $dir | Out-Null
            if (-not (Get-ChildItem -Path $src -Recurse -File -ErrorAction SilentlyContinue | Select-Object -First 1)) { Write-Log 'INFO' "$src is empty: nothing to archive"; exit 0 }
            Add-Type -AssemblyName System.IO.Compression.FileSystem
            $zip = Join-Path $dir ('storage_{0}Z.zip' -f (Get-Date).ToUniversalTime().ToString('yyyyMMddTHHmmss'))
            [IO.Compression.ZipFile]::CreateFromDirectory($src, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
            Write-Log 'OK' ("{0} ({1:N1} MB)" -f $zip, ((Get-Item $zip).Length / 1MB))
        }
        'prune' {
            $ret = $cfg.RetentionDays
            $removed = 0
            foreach ($kind in @('full', 'diff', 'log')) {
                $files = @(Get-BackupFiles $kind)
                $limit = (Get-Date).AddDays(-[int]$ret.$kind)
                $newest = $null
                if ($files.Count -gt 0) { $newest = $files[$files.Count - 1].FullName }
                foreach ($f in $files) {
                    if ($f.LastWriteTime -lt $limit -and $f.FullName -ne $newest) { Remove-Item $f.FullName -Force; $removed++ }
                }
            }
            $sdir = Join-Path $root 'storage'
            if (Test-Path $sdir) {
                $limit = (Get-Date).AddDays(-[int]$ret.storage)
                $zips = @(Get-ChildItem $sdir -Filter 'storage_*.zip' | Sort-Object Name)
                for ($i = 0; $i -lt $zips.Count - 1; $i++) { if ($zips[$i].LastWriteTime -lt $limit) { Remove-Item $zips[$i].FullName -Force; $removed++ } }
            }
            Write-Log 'OK' "$removed old backup file(s) deleted"
        }
    }
    exit 0
} catch {
    Write-Log 'ERROR' $_.Exception.Message
    exit 1
}
