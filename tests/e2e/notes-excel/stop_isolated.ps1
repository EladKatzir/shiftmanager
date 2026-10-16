<#
.SYNOPSIS
  Stop the ISOLATED ShiftManager instance on 127.0.0.1:5199 (and the mail sink, if run_isolated.ps1 -Mail started one).

.DESCRIPTION
  Safety rules (CLAUDE.md section 3 - executable lock policy):
   * Only a process that LISTENS on 127.0.0.1:5199 is considered, and it is stopped BY PID - never by image name.
   * Before stopping, its executable must be ShiftManager.exe inside a %TEMP%\sm-notes-pub* folder. Anything else
     holding the port (the developer's app, any other program) is reported with its PID and path and is NEVER killed.
   * A listener on 5199 bound to another address (0.0.0.0, ::, ::1) is reported and left alone.
   * After the stop the script waits until the process is gone and the port is free; if it is not, it reports
     BLOCKED and exits non-zero - callers must not rebuild or retry around that.

  Exit codes: 0 nothing running / stopped, 2 foreign process on 127.0.0.1:5199 (not touched),
              3 port 5199 held on another address (not touched), 4 the isolated instance would not stop (BLOCKED).

  Windows PowerShell 5.1:  powershell -ExecutionPolicy Bypass -File tests\e2e\notes-excel\stop_isolated.ps1

.PARAMETER RemoveWorktrees
  Also remove the read-only checkouts that `run_isolated.ps1 -Build <sha>` created under %TEMP%\sm-notes-wt
  (git worktree remove --force, then git worktree prune).
.PARAMETER Quiet
  Print only problems.
#>
[CmdletBinding()]
param(
    [switch]$RemoveWorktrees,
    [switch]$Quiet
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2

$Port = 5199
$Addr = '127.0.0.1'
$Temp = [System.IO.Path]::GetFullPath($env:TEMP).TrimEnd('\')
$EnvFile = Join-Path $Temp 'sm-notes-env.json'
$WtRoot = Join-Path $Temp 'sm-notes-wt'

function Write-Info([string]$Message) { if (-not $Quiet) { Write-Host $Message } }

function Test-IsolatedExe([string]$Path) {
    # True only for <TEMP>\sm-notes-pub*\ShiftManager.exe
    if (-not $Path) { return $false }
    $full = [System.IO.Path]::GetFullPath($Path)
    if ((Split-Path -Leaf $full) -ine 'ShiftManager.exe') { return $false }
    $dir = Split-Path -Parent $full
    $parent = (Split-Path -Parent $dir).TrimEnd('\')
    if ($parent -ine $Temp) { return $false }
    return ((Split-Path -Leaf $dir) -like 'sm-notes-pub*')
}

function Get-ProcInfo([int]$ProcId) {
    return Get-CimInstance -ClassName Win32_Process -Filter "ProcessId=$ProcId" -ErrorAction SilentlyContinue
}

function Wait-ProcessGone([int]$ProcId, [int]$TimeoutSec = 30) {
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    while ((Get-Date) -lt $deadline) {
        if (-not (Get-Process -Id $ProcId -ErrorAction SilentlyContinue)) { return $true }
        Start-Sleep -Milliseconds 200
    }
    return (-not (Get-Process -Id $ProcId -ErrorAction SilentlyContinue))
}

function Wait-PortFree([int]$TimeoutSec = 30) {
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    while ((Get-Date) -lt $deadline) {
        if (@(Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue).Count -eq 0) { return $true }
        Start-Sleep -Milliseconds 200
    }
    return (@(Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue).Count -eq 0)
}

function Set-EnvFileStopped {
    if (-not (Test-Path -LiteralPath $EnvFile)) { return }
    $j = Get-Content -LiteralPath $EnvFile -Raw | ConvertFrom-Json
    if ($j.PSObject.Properties['running']) { $j.running = $false } else { $j | Add-Member -NotePropertyName running -NotePropertyValue $false }
    $stamp = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    if ($j.PSObject.Properties['stoppedAt']) { $j.stoppedAt = $stamp } else { $j | Add-Member -NotePropertyName stoppedAt -NotePropertyValue $stamp }
    [System.IO.File]::WriteAllText($EnvFile, ($j | ConvertTo-Json -Depth 8) + "`n", (New-Object System.Text.UTF8Encoding($false)))
}

# --- 1. the instance on 127.0.0.1:5199 ----------------------------------------------------------------------------
$listeners = @(Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue)
$foreignAddr = @($listeners | Where-Object { $_.LocalAddress -ne $Addr })
if ($foreignAddr.Count -gt 0) {
    foreach ($c in $foreignAddr) {
        $pi = Get-ProcInfo $c.OwningProcess
        $p = if ($pi) { $pi.ExecutablePath } else { '<unknown>' }
        Write-Host "ABORT: port $Port is held on $($c.LocalAddress) by PID $($c.OwningProcess) ($p). Not touching it - free the port or stop that program yourself."
    }
    exit 3
}

$pids = @($listeners | Select-Object -ExpandProperty OwningProcess -Unique)
$stoppedAny = $false
foreach ($procId in $pids) {
    $pi = Get-ProcInfo $procId
    $path = if ($pi) { $pi.ExecutablePath } else { $null }
    if (-not (Test-IsolatedExe $path)) {
        $shown = if ($path) { $path } else { '<executable not readable>' }
        Write-Host "ABORT: 127.0.0.1:$Port is held by PID $procId ($shown), which is not a ShiftManager.exe under $Temp\sm-notes-pub*. Not killing it - stop it yourself or choose another approach."
        exit 2
    }
    Write-Info "Stopping isolated instance PID $procId ($path)"
    Stop-Process -Id $procId -ErrorAction Stop
    if (-not (Wait-ProcessGone $procId)) {
        Write-Host "BLOCKED: PID $procId ($path) did not exit within 30 s. Do not rebuild or retry around this - investigate the process."
        exit 4
    }
    $stoppedAny = $true
}
if ($pids.Count -gt 0 -and -not (Wait-PortFree)) {
    Write-Host "BLOCKED: 127.0.0.1:$Port is still listening after the isolated instance exited."
    exit 4
}
if ($pids.Count -eq 0) { Write-Info "No instance listening on ${Addr}:$Port." }
elseif ($stoppedAny) { Write-Info "Isolated instance stopped; port $Port is free." }

# --- 2. the mail sink started by `run_isolated.ps1 -Mail` ---------------------------------------------------------
if (Test-Path -LiteralPath $EnvFile) {
    $j = Get-Content -LiteralPath $EnvFile -Raw | ConvertFrom-Json
    $sinkPid = $null
    if ($j.PSObject.Properties['mail'] -and $j.mail -and $j.mail.PSObject.Properties['pid']) { $sinkPid = $j.mail.pid }
    if ($sinkPid) {
        $si = Get-ProcInfo ([int]$sinkPid)
        if ($si) {
            if ($si.CommandLine -like '*mail_sink.py*' -and $si.ExecutablePath -and ((Split-Path -Leaf $si.ExecutablePath) -like 'python*.exe')) {
                Write-Info "Stopping mail sink PID $sinkPid"
                Stop-Process -Id ([int]$sinkPid) -ErrorAction Stop
                if (-not (Wait-ProcessGone ([int]$sinkPid))) { Write-Host "BLOCKED: mail sink PID $sinkPid did not exit."; exit 4 }
            } else {
                Write-Host "NOTE: PID $sinkPid from sm-notes-env.json is not the mail sink any more ($($si.ExecutablePath)); leaving it alone."
            }
        }
    }
    Set-EnvFileStopped
}

# --- 3. stale worktrees on request ---------------------------------------------------------------------------------
if ($RemoveWorktrees) {
    $lines = & git -C $PSScriptRoot worktree list --porcelain
    if ($LASTEXITCODE -ne 0) { throw "git worktree list failed (exit $LASTEXITCODE)" }
    $removed = 0
    foreach ($l in $lines) {
        if ($l -notlike 'worktree *') { continue }
        $wt = [System.IO.Path]::GetFullPath($l.Substring(9).Trim())
        if ((Split-Path -Parent $wt).TrimEnd('\') -ieq $WtRoot) {
            Write-Info "Removing worktree $wt"
            & git -C $PSScriptRoot worktree remove --force $wt
            if ($LASTEXITCODE -ne 0) { throw "git worktree remove failed for $wt (exit $LASTEXITCODE)" }
            $removed++
        }
    }
    & git -C $PSScriptRoot worktree prune
    Write-Info "Removed $removed worktree(s)."
}

exit 0
