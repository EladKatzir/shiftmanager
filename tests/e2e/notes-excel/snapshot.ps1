<#
.SYNOPSIS
  Freeze ONE SQLite online-backup snapshot of the developer's app.db for every isolated E2E run.

.DESCRIPTION
  * Reads the source ONLY through the SQLite online-backup API opened mode=ro (python db.py backup) - the
    source database is never written.
  * Writes %TEMP%\sm-notes-src\app_<yyyyMMdd>.db and records its SHA-256 in baseline\source_snapshot.json.
    run_isolated.ps1 copies from this snapshot (never from the live dev DB); every golden file stores the hash and
    compare_baseline.py refuses to compare across different hashes.
  * Frozen means frozen: when baseline\source_snapshot.json already points at an intact snapshot the script only
    reports it. Re-capturing needs -Force and implies NEW goldens (the hash changes).
  * The default source is the app.db of the MAIN worktree (found through `git worktree list`), not the root of the
    checkout this script lives in - a linked worktree has no app.db.

  Windows PowerShell 5.1:  powershell -ExecutionPolicy Bypass -File tests\e2e\notes-excel\snapshot.ps1

.PARAMETER SourceDb
  Database to snapshot. Default: <main worktree>\app.db.
.PARAMETER OutDir
  Folder for the snapshot file. Default: %TEMP%\sm-notes-src.
.PARAMETER Force
  Re-capture although a valid frozen snapshot exists (new hash => new goldens).
#>
[CmdletBinding()]
param(
    [string]$SourceDb,
    [string]$OutDir,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2

$Harness = $PSScriptRoot
$DbPy = Join-Path $Harness 'db.py'
$SnapshotJson = Join-Path $Harness 'baseline\source_snapshot.json'
$Temp = [System.IO.Path]::GetFullPath($env:TEMP)
if (-not $OutDir) { $OutDir = Join-Path $Temp 'sm-notes-src' }

function Get-MainWorktreeRoot {
    # The first entry of `git worktree list --porcelain` is the main worktree.
    $lines = & git -C $Harness worktree list --porcelain
    if ($LASTEXITCODE -ne 0) { throw "git worktree list failed (exit $LASTEXITCODE)" }
    foreach ($l in $lines) {
        if ($l -like 'worktree *') { return [System.IO.Path]::GetFullPath($l.Substring(9).Trim()) }
    }
    throw 'git worktree list returned no worktree'
}

function Get-Sha256([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

$py = (Get-Command python -ErrorAction Stop).Source
if (-not (Test-Path -LiteralPath $DbPy)) { throw "db.py not found next to snapshot.ps1: $DbPy" }

# --- already frozen? -------------------------------------------------------------------------------------------
if ((Test-Path -LiteralPath $SnapshotJson) -and -not $Force) {
    $rec = Get-Content -LiteralPath $SnapshotJson -Raw | ConvertFrom-Json
    $file = Join-Path $OutDir $rec.snapshotFile
    if (-not (Test-Path -LiteralPath $file)) {
        throw "baseline\source_snapshot.json records $($rec.snapshotFile) but $file is missing. The goldens depend on that exact hash - restore the file or re-capture explicitly with -Force (and capture new goldens)."
    }
    $actual = Get-Sha256 $file
    if ($actual -ne $rec.sha256) {
        throw "$file hash $actual differs from the recorded $($rec.sha256). Refusing to continue - re-capture explicitly with -Force (and capture new goldens)."
    }
    Write-Host "Snapshot already frozen: $file"
    Write-Host "  sha256 $actual"
    Write-Host "  latest migration $($rec.latestMigration), users $($rec.userCount)"
    exit 0
}

# --- source ----------------------------------------------------------------------------------------------------
$sourceLabel = 'explicit -SourceDb'
if (-not $SourceDb) {
    $SourceDb = Join-Path (Get-MainWorktreeRoot) 'app.db'
    $sourceLabel = 'dev app.db of the main worktree'
}
$SourceDb = [System.IO.Path]::GetFullPath($SourceDb)
if (-not (Test-Path -LiteralPath $SourceDb)) { throw "Source database not found: $SourceDb" }
# the isolated instance database of ANY lane (lane 1: sm-notes-db, lane N: sm-notes-db-lN - HX-04, lanes 3-5 PT-S0)
. (Join-Path $Harness 'lane.ps1')       # the lane table: Get-LaneNumbers / Get-LaneConfig (functions only, no side effects)
foreach ($isolatedDb in @(Get-LaneNumbers | ForEach-Object { Join-Path (Get-LaneConfig -Lane $_ -Temp $Temp).db_dir 'app.db' })) {
    if ($SourceDb -ieq $isolatedDb) { throw 'Refusing to snapshot the isolated instance database itself.' }
}

# --- snapshot --------------------------------------------------------------------------------------------------
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$name = 'app_' + (Get-Date -Format 'yyyyMMdd') + '.db'
$dest = Join-Path $OutDir $name
if (Test-Path -LiteralPath $dest) {
    if (-not $Force) { throw "$dest already exists (taken earlier today) but no baseline\source_snapshot.json matches it. Pass -Force to replace it." }
    foreach ($f in @($dest, "$dest-wal", "$dest-shm")) {
        if (Test-Path -LiteralPath $f) {
            Set-ItemProperty -LiteralPath $f -Name IsReadOnly -Value $false
            Remove-Item -LiteralPath $f -Force
        }
    }
}

Write-Host "Snapshotting $SourceDb (mode=ro, online backup) -> $dest"
$out = & $py $DbPy backup $SourceDb $dest
if ($LASTEXITCODE -ne 0) { throw "db.py backup failed (exit $LASTEXITCODE)" }

$desc = (& $py $DbPy describe $dest) | ConvertFrom-Json
if ($LASTEXITCODE -ne 0) { throw "db.py describe failed (exit $LASTEXITCODE)" }
if ($desc.integrity -ne 'ok') { throw "quick_check on the snapshot returned: $($desc.integrity)" }
$sha = Get-Sha256 $dest
if ($sha -ne $desc.sha256) { throw "snapshot changed while it was being described ($sha vs $($desc.sha256))" }

# Frozen: the snapshot file is read-only, so nothing can write to it by accident (readers use mode=ro).
Set-ItemProperty -LiteralPath $dest -Name IsReadOnly -Value $true

$srcInfo = Get-Item -LiteralPath $SourceDb
$head = (& git -C $Harness rev-parse HEAD).Trim()
$record = [ordered]@{
    snapshotFile       = $name
    snapshotDirectory  = '%TEMP%\sm-notes-src'
    sha256             = $sha
    bytes              = (Get-Item -LiteralPath $dest).Length
    createdUtc         = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    source             = $sourceLabel
    sourceLastWriteUtc = $srcInfo.LastWriteTimeUtc.ToString('yyyy-MM-ddTHH:mm:ssZ')
    sourceHadWal       = (Test-Path -LiteralPath "$SourceDb-wal")
    latestMigration    = $desc.latestMigration
    tableCount         = $desc.tableCount
    userCount          = $desc.userCount
    harnessGitHead     = $head
    note               = 'Frozen source for every isolated run. Re-capturing = a new snapshot AND new goldens, explicitly (snapshot.ps1 -Force).'
}
$json = $record | ConvertTo-Json -Depth 4
[System.IO.File]::WriteAllText($SnapshotJson, $json + "`n", (New-Object System.Text.UTF8Encoding($false)))

Write-Host "Snapshot frozen: $dest"
Write-Host "  sha256 $sha"
Write-Host "  latest migration $($desc.latestMigration), users $($desc.userCount)"
Write-Host "  recorded in $SnapshotJson"
exit 0
