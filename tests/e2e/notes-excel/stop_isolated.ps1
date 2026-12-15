<#
.SYNOPSIS
  Stop the ISOLATED ShiftManager instance of a lane (lane 1: 127.0.0.1:5199, lane 2: 5198, lane 3: 5197, lane 4: 5196, lane 5: 5195) and the mail sink, if run_isolated.ps1 -Mail started one.

.DESCRIPTION
  Safety rules (CLAUDE.md section 3 - executable lock policy):
   * Only a process that LISTENS on the lane's port on 127.0.0.1 is considered (lane 1: 5199, lane N: 5200-N), and it is stopped BY PID - never by image name.
   * Before stopping, its executable must be ShiftManager.exe inside THIS LANE's publish folder under %TEMP%: lane 1 = sm-notes-pub*
     (never the folder of lanes 2-5), lane N = sm-notes-pub[-<sha>]-lN exactly. Anything else holding the port (the developer's app, another
     lane's instance, any other program) is reported with its PID and path and is NEVER killed.
   * A listener on the lane's port bound to another address (0.0.0.0, ::, ::1) is reported and left alone.
   * After the stop the script waits until the process is gone and the port is free; if it is not, it reports
     BLOCKED and exits non-zero - callers must not rebuild or retry around that.
   * The mail sink is stopped only when it is the PID recorded in THIS lane's env file, runs mail_sink.py and was started on this lane's mail port.
   * Everything else (env file, worktree folder) derives from the lane: this script never touches another lane's files.

  Exit codes: 0 nothing running / stopped, 2 foreign process on the lane's 127.0.0.1 port (not touched),
              3 the lane's port held on another address (not touched), 4 the isolated instance would not stop (BLOCKED),
              64 the lane is refused (only 1 to 5 exist; -Lane and SM_LANE must agree).

  Windows PowerShell 5.1:  powershell -ExecutionPolicy Bypass -File tests\e2e\notes-excel\stop_isolated.ps1 [-Lane 2..5]

.PARAMETER Lane
  1 (default: today's instance on 127.0.0.1:5199) or 2..5 (127.0.0.1:5200-N, folders with the suffix -lN). When omitted, the environment
  variable SM_LANE is used; with neither the lane is 1. A port is never given free-form.
.PARAMETER RemoveWorktrees
  Also remove the read-only checkouts that `run_isolated.ps1 -Build <sha>` created for THIS lane under %TEMP%\sm-notes-wt (lane N: sm-notes-wt-lN)
  (git worktree remove --force, then git worktree prune). Another lane's checkouts are never touched.
.PARAMETER Quiet
  Print only problems.
#>
[CmdletBinding()]
param(
    [string]$Lane,
    [switch]$RemoveWorktrees,
    [switch]$Quiet
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2

. (Join-Path $PSScriptRoot 'lane.ps1')
try {
    $LaneNo = Resolve-LaneNumber -Requested $Lane -FromEnv $env:SM_LANE
} catch {
    Write-Host "REFUSED: $($_.Exception.Message)"
    exit 64
}

$Temp = [System.IO.Path]::GetFullPath($env:TEMP).TrimEnd('\')
$LaneCfg = Get-LaneConfig -Lane $LaneNo -Temp $Temp
$Port = $LaneCfg.port
$MailPort = $LaneCfg.mail_port
$Addr = $LaneCfg.host
$EnvFile = $LaneCfg.env_file
$WtRoot = $LaneCfg.wt_root
$LaneTag = if ($LaneNo -eq 1) { '' } else { " [lane $LaneNo]" }
$PubPattern = if ($LaneNo -eq 1) { 'sm-notes-pub*' } else { "sm-notes-pub*-l$LaneNo (the publish folder of lane $LaneNo)" }   # only used in messages; the decision is Test-LanePublishExe

function Write-Info([string]$Message) { if (-not $Quiet) { Write-Host $Message } }

function Test-IsolatedExe([string]$Path) {
    # True only for <TEMP>\<this lane's publish folder>\ShiftManager.exe (lane 1: sm-notes-pub*, never the folder of lanes 2-5; lane N: sm-notes-pub[-sha]-lN)
    return (Test-LanePublishExe -Path $Path -Lane $LaneNo -Temp $Temp)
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

# --- 1. the instance on the lane's port (lane 1: 127.0.0.1:5199, lane N: 127.0.0.1:5200-N) ---------------------------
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
        Write-Host "ABORT: 127.0.0.1:$Port is held by PID $procId ($shown), which is not a ShiftManager.exe under $Temp\$PubPattern. Not killing it - stop it yourself or choose another approach."
        exit 2
    }
    Write-Info "Stopping isolated instance$LaneTag PID $procId ($path)"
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
if ($pids.Count -eq 0) { Write-Info "No instance listening on ${Addr}:$Port.$LaneTag" }
elseif ($stoppedAny) { Write-Info "Isolated instance stopped; port $Port is free.$LaneTag" }

# --- 2. the mail sink started by `run_isolated.ps1 -Mail` ---------------------------------------------------------
if (Test-Path -LiteralPath $EnvFile) {
    $j = Get-Content -LiteralPath $EnvFile -Raw | ConvertFrom-Json
    $sinkPid = $null
    if ($j.PSObject.Properties['mail'] -and $j.mail -and $j.mail.PSObject.Properties['pid']) { $sinkPid = $j.mail.pid }
    if ($sinkPid) {
        $si = Get-ProcInfo ([int]$sinkPid)
        if ($si) {
            # it must be a mail_sink.py started on THIS lane's mail port (lane 1: 5299, lane N: 5300-N)
            if ($si.CommandLine -like '*mail_sink.py*' -and ([string]$si.CommandLine -match "--port\s+$MailPort(?!\d)") -and $si.ExecutablePath -and ((Split-Path -Leaf $si.ExecutablePath) -like 'python*.exe')) {
                Write-Info "Stopping mail sink PID $sinkPid"
                Stop-Process -Id ([int]$sinkPid) -ErrorAction Stop
                if (-not (Wait-ProcessGone ([int]$sinkPid))) { Write-Host "BLOCKED: mail sink PID $sinkPid did not exit."; exit 4 }
            } else {
                # lane 1: the exact text it always had; lanes 2-5 name their lane and port
                $sinkName = if ($LaneNo -eq 1) { 'the mail sink' } else { "the mail sink of lane $LaneNo (port $MailPort)" }
                Write-Host "NOTE: PID $sinkPid from $(Split-Path -Leaf $EnvFile) is not $sinkName any more ($($si.ExecutablePath)); leaving it alone."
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
    Write-Info "Removed $removed worktree(s).$LaneTag"
}

exit 0
