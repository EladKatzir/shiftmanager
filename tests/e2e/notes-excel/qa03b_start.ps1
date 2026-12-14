<#
.SYNOPSIS
  QA-03b: start an ALREADY PUBLISHED build of lane 1 on the existing DB copy (no publish, no copy) - optionally after adding another
  publish folder's Data Protection keys to the ring.  Lane 1 only (127.0.0.1:5199).

.DESCRIPTION
  run_isolated.ps1 always deletes and republishes its publish folder, and the app keeps its Data Protection keys (cookies, antiforgery tokens)
  INSIDE that folder (Program.cs: AppContext.BaseDirectory\DataProtection-Keys).  On a real site the keys survive a deploy; here a different
  publish folder means different keys, so a browser tab opened on the previous build could not even authenticate against the next one and the
  NT-66 "old tab across the deploy" drill would test the harness, not the app.  This script is what a site deploy looks like for the keys: the
  previous build's key files are added to the new build's ring before it starts (keys are DPAPI machine-bound, same machine).

  Everything else is what run_isolated.ps1 does for a start: same environment variables from the lane's env file, same detached start
  (cmd.exe, stdout/stderr to the lane's instance logs), same readiness wait on /Auth/Login, same env-file bookkeeping, same listener check.
  Stop with stop_isolated.ps1 -Lane 1 (it only stops ShiftManager.exe under sm-notes-pub*).

.PARAMETER Build      the 7-hex sha whose publish folder exists (sm-notes-pub-<sha>)
.PARAMETER KeysFrom   a publish folder whose DataProtection-Keys\*.xml are copied into the new build's folder first (optional)
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][ValidatePattern('^[0-9a-f]{7}$')][string]$Build,
    [string]$KeysFrom,
    [ValidateSet('Development', 'Production')][string]$Environment = 'Production',
    [int]$StartupTimeoutSec = 420
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2
$Temp = [System.IO.Path]::GetFullPath($env:TEMP).TrimEnd('\')
$EnvFile = Join-Path $Temp 'sm-notes-env.json'
$Pub = Join-Path $Temp ("sm-notes-pub-" + $Build)
$Exe = Join-Path $Pub 'ShiftManager.exe'
$Base = 'http://127.0.0.1:5199'
if (-not (Test-Path -LiteralPath $Exe)) { throw "no published build at $Pub (run run_isolated.ps1 -Build $Build first)" }
if (@(Get-NetTCPConnection -State Listen -LocalPort 5199 -ErrorAction SilentlyContinue).Count -gt 0) { throw 'port 5199 is in use - stop the lane first (stop_isolated.ps1 -Lane 1)' }
$e = Get-Content -LiteralPath $EnvFile -Raw | ConvertFrom-Json
if ($e.SM_DB -ine (Join-Path $Temp 'sm-notes-db\app.db')) { throw 'env file is not lane 1' }

if ($KeysFrom) {
    $src = Join-Path $KeysFrom 'DataProtection-Keys'
    $dst = Join-Path $Pub 'DataProtection-Keys'
    New-Item -ItemType Directory -Force -Path $dst | Out-Null
    $n = 0
    foreach ($f in Get-ChildItem -LiteralPath $src -Filter '*.xml') {
        if (-not (Test-Path -LiteralPath (Join-Path $dst $f.Name))) { Copy-Item -LiteralPath $f.FullName -Destination $dst; $n++ }
    }
    Write-Host "added $n Data Protection key file(s) from $KeysFrom"
}

foreach ($v in 'ASPNETCORE_URLS', 'DOTNET_ENVIRONMENT', 'urls') { [Environment]::SetEnvironmentVariable($v, $null, 'Process') }
$childEnv = [ordered]@{
    ASPNETCORE_ENVIRONMENT     = $Environment
    ConnectionStrings__Default = [string]$e.connectionString
    Backup__Directory          = [string]$e.backupDirectory
    ApiKeyHmacSecret           = [string]$e.hmacSecret
    EnableHttpsRedirection     = 'false'
    Email__Enabled             = 'false'
}
foreach ($k in $childEnv.Keys) { [Environment]::SetEnvironmentVariable($k, [string]$childEnv[$k], 'Process') }
$outLog = [string]$e.logOut; $errLog = [string]$e.logErr
$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = $env:ComSpec
$psi.Arguments = '/S /C ""' + $Exe + '" --urls ' + $Base + ' > "' + $outLog + '" 2> "' + $errLog + '" < NUL"'
$psi.WorkingDirectory = $Pub
$psi.UseShellExecute = $true
$psi.WindowStyle = [System.Diagnostics.ProcessWindowStyle]::Hidden
$startedUtc = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
try { $proc = [System.Diagnostics.Process]::Start($psi) } finally { foreach ($k in $childEnv.Keys) { [Environment]::SetEnvironmentVariable($k, $null, 'Process') } }

$sw = [System.Diagnostics.Stopwatch]::StartNew()
$ok = $false
while ($sw.Elapsed.TotalSeconds -lt $StartupTimeoutSec) {
    if ($proc.HasExited) { throw "process exited with code $($proc.ExitCode) before /Auth/Login answered" }
    try { $r = Invoke-WebRequest -Uri "$Base/Auth/Login" -UseBasicParsing -TimeoutSec 5 -MaximumRedirection 0; if ($r.StatusCode -eq 200) { $ok = $true; break } } catch { }
    Start-Sleep -Milliseconds 500
}
if (-not $ok) { throw "timed out after $StartupTimeoutSec s" }
$secs = [math]::Round($sw.Elapsed.TotalSeconds, 1)
$owner = @(Get-NetTCPConnection -LocalAddress 127.0.0.1 -LocalPort 5199 -State Listen | Select-Object -ExpandProperty OwningProcess -Unique)
if ($owner.Count -ne 1) { throw "listener PIDs: $($owner -join ',')" }
$pi = Get-CimInstance Win32_Process -Filter "ProcessId=$($owner[0])"
if ($pi.ParentProcessId -ne $proc.Id -or ([string]$pi.ExecutablePath) -ine $Exe) { throw "the listener is not the process this script started" }

$full = (& git -C (Join-Path $Temp ("sm-notes-wt\" + $Build)) rev-parse HEAD).Trim()
$h = [ordered]@{}
foreach ($p in $e.PSObject.Properties) { $h[$p.Name] = $p.Value }
$h['pid'] = [int]$owner[0]; $h['running'] = $true; $h['buildSha'] = $full; $h['buildDirty'] = $false; $h['buildRef'] = $Build
$h['publishDir'] = $Pub; $h['environment'] = $Environment; $h['keepDb'] = $true; $h['startedAt'] = $startedUtc; $h['startupSeconds'] = $secs
[System.IO.File]::WriteAllText($EnvFile, (($h | ConvertTo-Json -Depth 8) + "`n"), (New-Object System.Text.UTF8Encoding($false)))
Write-Host "Ready. SM_BASE=$Base PID=$($owner[0]) env=$Environment build=$Build startup=${secs}s (qa03b_start.ps1: no publish)"
exit 0
