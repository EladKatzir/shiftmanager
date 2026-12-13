<#
.SYNOPSIS
  QA-01 / C5: two harness guards that no normal run ever provokes, exercised on purpose (lane-aware, throwaway data only).

.DESCRIPTION
  -Check Listener            The ABORT guard of run_isolated.ps1: Get-ListenerPid must refuse "a foreign process answers on the lane's port".
                             The REAL function text is parsed out of run_isolated.ps1 (nothing re-typed) and called against the lane's RUNNING
                             instance (start it first: run_isolated.ps1 -Lane N ...): the right parent + exe returns the PID (control); a wrong parent
                             PID, a wrong expected exe, a port nobody listens on and a foreign listener (the lane's mail sink, if it runs) must THROW.
  -Check ProductionRefusal   Program.cs: a non-Development start WITHOUT ApiKeyHmacSecret must refuse to start (InvalidOperationException "SECURITY:
                             ApiKeyHmacSecret is not configured"). The lane's published ShiftManager.exe is started in Production on a THROWAWAY copy of the
                             frozen snapshot (never the lane's database) with no ApiKeyHmacSecret; it must exit by itself, without ever listening, and say so on
                             stderr. The lane's instance must be STOPPED first (the port is needed; stop_isolated.ps1 -Lane N). The control (the same exe in
                             Production WITH the secret starts) is run_isolated.ps1 -Environment Production, which always passes a per-run secret.

  Exit codes: 0 every case behaved as expected, 1 a case did not, 2 precondition missing (instance not running / port in use / files missing), 64 lane refused.

  Windows PowerShell 5.1:
    powershell -ExecutionPolicy Bypass -File tests\e2e\notes-excel\qa01_c5_harness_checks.ps1 -Lane 2 -Check Listener
    powershell -ExecutionPolicy Bypass -File tests\e2e\notes-excel\qa01_c5_harness_checks.ps1 -Lane 2 -Check ProductionRefusal
#>
[CmdletBinding()]
param(
    [string]$Lane,
    [Parameter(Mandatory)][ValidateSet('Listener', 'ProductionRefusal')][string]$Check,
    [int]$WaitSec = 150
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2
. (Join-Path $PSScriptRoot 'lane.ps1')
try { $LaneNo = Resolve-LaneNumber -Requested $Lane -FromEnv $env:SM_LANE } catch { Write-Host "REFUSED: $($_.Exception.Message)"; exit 64 }
$Temp = [System.IO.Path]::GetFullPath($env:TEMP).TrimEnd('\')
$Cfg = Get-LaneConfig -Lane $LaneNo -Temp $Temp
if (-not (Test-Path -LiteralPath $Cfg.env_file)) { Write-Host "no env file $($Cfg.env_file): run_isolated.ps1 -Lane $LaneNo first"; exit 2 }
$EnvInfo = Get-Content -LiteralPath $Cfg.env_file -Raw | ConvertFrom-Json     # read for paths only: nothing of it (the lane's secret) is ever printed
$Addr = $Cfg.host

function Get-Listeners([int]$LocalPort) {
    return ,@(Get-NetTCPConnection -LocalAddress $Addr -LocalPort $LocalPort -State Listen -ErrorAction SilentlyContinue | Select-Object -ExpandProperty OwningProcess -Unique)
}

$failed = 0
function Expect([string]$Name, [bool]$Ok, [string]$Detail) {
    if ($Ok) { Write-Host "  PASS  $Name - $Detail" } else { Write-Host "  FAIL  $Name - $Detail"; $script:failed++ }
}

if ($Check -eq 'Listener') {
    $RunIsolated = Join-Path $PSScriptRoot 'run_isolated.ps1'
    $tokens = $null; $errs = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($RunIsolated, [ref]$tokens, [ref]$errs)
    $fn = $ast.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Get-ListenerPid' }, $true)
    if (-not $fn) { Write-Host 'Get-ListenerPid not found in run_isolated.ps1'; exit 2 }
    Invoke-Expression $fn.Extent.Text
    $owner = Get-Listeners $Cfg.port
    if ($owner.Count -ne 1) { Write-Host "precondition: expected exactly one listener on ${Addr}:$($Cfg.port), got '$($owner -join ',')' - start the lane first"; exit 2 }
    $pi = Get-CimInstance Win32_Process -Filter "ProcessId=$($owner[0])"
    $parent = [int]$pi.ParentProcessId
    $exe = [string]$pi.ExecutablePath
    Write-Host "lane $LaneNo instance: pid $($owner[0]), parent $parent, $(Split-Path -Leaf $exe)"
    $freePort = $Cfg.port - 1
    while ((Get-Listeners $freePort).Count -gt 0) { $freePort-- }

    function Invoke-Case([scriptblock]$Block) {
        try { return @{ Threw = $false; Text = [string](& $Block) } } catch { return @{ Threw = $true; Text = $_.Exception.Message } }
    }
    $r = Invoke-Case { Get-ListenerPid $Addr $Cfg.port $parent $exe }
    Expect 'right parent + right exe (control)' (-not $r.Threw -and $r.Text -eq [string]$owner[0]) "returned '$($r.Text)'"
    $r = Invoke-Case { Get-ListenerPid $Addr $Cfg.port ($parent + 1) $exe }
    Expect 'wrong parent pid' ($r.Threw -and $r.Text -like '*whose parent is not the process we started*') $r.Text
    $r = Invoke-Case { Get-ListenerPid $Addr $Cfg.port $parent 'C:\does\not\ShiftManager.exe' }
    Expect 'wrong expected exe' ($r.Threw -and $r.Text -like '*expected*') $r.Text
    $r = Invoke-Case { Get-ListenerPid $Addr $freePort $parent $exe }
    Expect "free port $freePort (nothing listens)" ($r.Threw -and $r.Text -like '*expected exactly one*') $r.Text
    $sink = Get-Listeners $Cfg.mail_port
    if ($sink.Count -eq 1) {
        $spi = Get-CimInstance Win32_Process -Filter "ProcessId=$($sink[0])"
        $r = Invoke-Case { Get-ListenerPid $Addr $Cfg.mail_port ([int]$spi.ParentProcessId) $exe }
        Expect "foreign listener (the lane's mail sink) taken for the app" ($r.Threw -and $r.Text -like '*expected*') $r.Text
    } else {
        Write-Host '  (no mail sink on the lane: the foreign-listener case is skipped; start the lane with -Mail to include it)'
    }
}

if ($Check -eq 'ProductionRefusal') {
    if ((Get-Listeners $Cfg.port).Count -gt 0) { Write-Host "precondition: ${Addr}:$($Cfg.port) is in use - stop the lane first (stop_isolated.ps1 -Lane $LaneNo)"; exit 2 }
    $exe = Join-Path ([string]$EnvInfo.publishDir) 'ShiftManager.exe'
    $snapRec = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'baseline\source_snapshot.json') -Raw | ConvertFrom-Json
    $snap = Join-Path (Join-Path $Temp 'sm-notes-src') $snapRec.snapshotFile
    if (-not (Test-Path -LiteralPath $exe)) { Write-Host "precondition: $exe does not exist (run_isolated.ps1 -Lane $LaneNo -Build <sha> publishes it)"; exit 2 }
    if (-not (Test-Path -LiteralPath $snap)) { Write-Host "precondition: the frozen snapshot $snap does not exist"; exit 2 }
    $work = Join-Path $Temp ("sm-notes-qa01-c5-l$LaneNo")          # this check's own throwaway folder (removed at the end)
    New-Item -ItemType Directory -Force -Path $work | Out-Null
    $db = Join-Path $work 'app.db'
    Copy-Item -LiteralPath $snap -Destination $db -Force
    $out = Join-Path $work 'start.out.log'; $err = Join-Path $work 'start.err.log'
    foreach ($k in 'ASPNETCORE_URLS', 'DOTNET_ENVIRONMENT', 'urls', 'ApiKeyHmacSecret') { [Environment]::SetEnvironmentVariable($k, $null, 'Process') }
    $env:ASPNETCORE_ENVIRONMENT = 'Production'
    $env:ConnectionStrings__Default = "Data Source=$db"
    $env:Backup__Directory = (Join-Path $work 'backups')
    $env:Email__Enabled = 'false'
    try {
        $p = Start-Process -FilePath $exe -ArgumentList "--urls http://${Addr}:$($Cfg.port)" -WorkingDirectory (Split-Path -Parent $exe) -PassThru -WindowStyle Hidden `
            -RedirectStandardOutput $out -RedirectStandardError $err
    } finally {
        foreach ($k in 'ASPNETCORE_ENVIRONMENT', 'ConnectionStrings__Default', 'Backup__Directory', 'Email__Enabled') { [Environment]::SetEnvironmentVariable($k, $null, 'Process') }
    }
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $everListened = $false
    while ($sw.Elapsed.TotalSeconds -lt $WaitSec -and -not $p.HasExited) {
        if ((Get-Listeners $Cfg.port).Count -gt 0) { $everListened = $true }
        Start-Sleep -Milliseconds 500
    }
    $exited = $p.HasExited
    $secs = [math]::Round($sw.Elapsed.TotalSeconds, 1)
    if (-not $exited) { Stop-Process -Id $p.Id -ErrorAction SilentlyContinue; $p.WaitForExit(20000) | Out-Null }   # our own process, by PID
    $errText = if (Test-Path -LiteralPath $err) { Get-Content -LiteralPath $err -Raw } else { '' }
    Expect 'the process exits by itself' $exited "exited=$exited after $secs s"
    Expect 'it never listened' (-not $everListened) "listened=$everListened"
    Expect 'stderr names the missing secret' ($errText -like '*ApiKeyHmacSecret is not configured*') (($errText -split "`n" | Select-Object -First 1).Trim())
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue                             # the throwaway folder of THIS check only
    Expect 'throwaway folder removed' (-not (Test-Path -LiteralPath $work)) $work
}

if ($failed -gt 0) { Write-Host "$failed case(s) did not behave as expected"; exit 1 }
Write-Host 'every case behaved as expected'
exit 0
