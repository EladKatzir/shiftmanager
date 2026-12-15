<#
.SYNOPSIS
  Build and start an ISOLATED ShiftManager instance (lane 1: 127.0.0.1:5199, lane 2: 5198, lane 3: 5197, lane 4: 5196, lane 5: 5195) on a fresh copy of the frozen source snapshot.

.DESCRIPTION
  Never touches the developer's app (:5000) or its app.db. Up to five lanes can run side by side (one per agent, README 'Browser lanes'):
  lane 1 is today's instance (no -Lane = lane 1, everything below as it always was); lane N (2-5) uses the SAME names with the suffix -lN and
  its own port (5200-N), DB copy, env file, logs, evidence root, build checkouts and PUBLISH folder. Steps (lane 1 names shown):
   1. Stop the process LISTENING on 127.0.0.1:5199 - by PID, only after verifying it is ShiftManager.exe under THIS LANE's
      %TEMP%\sm-notes-pub* folder (stop_isolated.ps1 does the check; anything else aborts the run, never killed).
   2. Publish the selected build with `dotnet publish -c Release` into a folder that no process uses:
        default           the current checkout            -> %TEMP%\sm-notes-pub
        -Build <sha>      a read-only checkout made with `git worktree add --detach %TEMP%\sm-notes-wt\<sha> <sha>`
                          (the working tree is never touched)  -> %TEMP%\sm-notes-pub-<sha>
      Lane N: %TEMP%\sm-notes-wt-lN\<sha> -> %TEMP%\sm-notes-pub[-<sha>]-lN. A publish folder is NEVER shared between lanes: the app writes into
      its own folder (Archives), and a lane republishes (deletes and rebuilds) its folder on every start - a lane can only ever delete its own.
   3. Unless -KeepDb: a fresh copy of the source with the SQLite online-backup API to %TEMP%\sm-notes-db\app.db
      (stale -wal/-shm deleted first). -CopyOnly stops here. The frozen snapshot (%TEMP%\sm-notes-src) is only READ, by both lanes.
   4. Start the apphost ShiftManager.exe from the publish folder on 127.0.0.1:5199 with ASPNETCORE_ENVIRONMENT,
      ConnectionStrings__Default, Backup__Directory, ApiKeyHmacSecret (+ Production / mail overrides).
   5. Wait for /Auth/Login = 200 (default timeout 420 s, see -StartupTimeoutSec; the elapsed time is recorded).
   6. Write %TEMP%\sm-notes-env.json (SM_BASE, SM_DB, SM_EVID, PID, build sha, environment, connection string, ...); lane N writes
      %TEMP%\sm-notes-env-lN.json and adds "lane": N.

  Locked file / file in use / stale binary => the script stops with BLOCKED (exit 5). It does not retry or work around.

  Windows PowerShell 5.1:  powershell -ExecutionPolicy Bypass -File tests\e2e\notes-excel\run_isolated.ps1 [-Lane 2..5] [options]
  Then:                    python tests\e2e\notes-excel\run_e2e.py [--lane 2..5]       (needs SM_TEST_PWD, see README.md)

  Exit codes: 0 ready / copy made, 2 foreign process on the lane's port, 3 port held on another address, 5 BLOCKED (locked file),
              6 start-up failed (started processes stopped and verified), 64 the lane or a port option is refused.

.PARAMETER Lane
  1 (default: today's instance, 127.0.0.1:5199) or 2..5 (127.0.0.1:5200-N, own folders with the suffix -lN). When omitted, the environment
  variable SM_LANE is used; with neither the lane is 1. Any other value is refused (exit 64). Ports always derive from the lane.
.PARAMETER Build
  Commit to build (e.g. e02fd55). Default: the current checkout (uncommitted changes included; recorded as buildDirty).
.PARAMETER KeepDb
  Restart on the existing copy (no new copy). The per-run HMAC secret is reused so API keys created earlier still work.
.PARAMETER CopyOnly
  Make the fresh copy and stop without starting an instance.
.PARAMETER SourceDb
  Database to copy. Default: the frozen snapshot recorded in baseline\source_snapshot.json (hash verified). A dense performance data file belongs to
  a lane (lane 1: %TEMP%\sm-notes-dense, lane N: %TEMP%\sm-notes-dense-lN): a file inside ANOTHER lane's folder is refused.
.PARAMETER Environment
  Development (default; dev seeders run) or Production (release state: no dev seeders, personas come from the snapshot).
.PARAMETER Mail
  Start tests\e2e\notes-excel\mail_sink.py on 127.0.0.1:5299 (lane N: 5300-N) and point Email__* at it.
.PARAMETER MailPort
  Kept for old command lines: it must equal the lane's mail sink port (lane 1: 5299, lane N: 5300-N); anything else is refused (exit 64).
.PARAMETER StartupTimeoutSec
  How long to wait for /Auth/Login (default 420). Measured on this machine: 74-120 s when idle, up to 271.6 s while a parallel job runs
  the full xUnit suite. The elapsed time is always recorded (env file: startupSeconds); a timeout names this parameter and the elapsed time.
#>
[CmdletBinding()]
param(
    [string]$Build,
    [switch]$KeepDb,
    [switch]$CopyOnly,
    [string]$SourceDb,
    [ValidateSet('Development', 'Production')][string]$Environment = 'Development',
    [switch]$Mail,
    [int]$MailPort,
    [int]$StartupTimeoutSec = 420,
    # HX-04: declared LAST so the positions of the parameters above are what they were before the lanes existed
    # (`run_isolated.ps1 e02fd55` still means -Build e02fd55; -Lane is always given by name).
    [string]$Lane
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2

# ------------------------------------------------------------------------------------------------------------------
# Constants
# ------------------------------------------------------------------------------------------------------------------
$Harness = $PSScriptRoot
. (Join-Path $Harness 'lane.ps1')       # the lane table (HX-04, lanes 1-5): ports and folder names of every lane
try {
    $LaneNo = Resolve-LaneNumber -Requested $Lane -FromEnv $env:SM_LANE
} catch {
    Write-Host "REFUSED: $($_.Exception.Message)"
    exit 64
}
$Temp = [System.IO.Path]::GetFullPath($env:TEMP).TrimEnd('\')
$LaneCfg = Get-LaneConfig -Lane $LaneNo -Temp $Temp
$Addr = $LaneCfg.host
$Port = $LaneCfg.port
$BaseUrl = $LaneCfg.base
$DbDir = $LaneCfg.db_dir
$DbPath = Join-Path $DbDir 'app.db'
$BackupDir = $LaneCfg.backup_dir
$EnvFile = $LaneCfg.env_file
$EvidRoot = $LaneCfg.evid_root
$LogDir = $LaneCfg.log_dir
$WtRoot = $LaneCfg.wt_root
$LaneTag = if ($LaneNo -eq 1) { '' } else { " [lane $LaneNo]" }
if ($PSBoundParameters.ContainsKey('MailPort') -and ($MailPort -ne $LaneCfg.mail_port)) {
    Write-Host "REFUSED: -MailPort $MailPort - the mail sink port derives from the lane (lane ${LaneNo}: $($LaneCfg.mail_port)); a port is never given free-form."
    exit 64
}
$MailPort = $LaneCfg.mail_port
$SnapshotJson = Join-Path $Harness 'baseline\source_snapshot.json'
$SnapshotDir = Join-Path $Temp 'sm-notes-src'
$StopScript = Join-Path $Harness 'stop_isolated.ps1'
$DbPy = Join-Path $Harness 'db.py'
$MailPy = Join-Path $Harness 'mail_sink.py'

function Stop-Blocked([string]$Message) {
    Write-Host "BLOCKED: $Message"
    Write-Host 'Do not rebuild or retry around this (CLAUDE.md section 3). Stop whatever holds the file, then run again.'
    exit 5
}

function Get-Sha256([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Remove-PathStrict([string]$Path) {
    # Remove a file or folder; any failure is a lock => BLOCKED (never ignored).
    if (-not (Test-Path -LiteralPath $Path)) { return }
    try {
        Remove-Item -LiteralPath $Path -Recurse -Force -ErrorAction Stop
    } catch {
        Stop-Blocked "cannot delete $Path - $($_.Exception.Message)"
    }
}

function Invoke-Git([string[]]$GitArgs) {
    $out = & git @GitArgs
    if ($LASTEXITCODE -ne 0) { throw "git $($GitArgs -join ' ') failed (exit $LASTEXITCODE)" }
    return $out
}

function Wait-HttpOk([string]$Url, [int]$TimeoutSec, $Proc) {
    # Polls until GET $Url answers 200. Returns elapsed seconds; throws when the process dies or time runs out.
    # The timeout message names the LAST observed HTTP status / exception so a hung start-up can be diagnosed.
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $last = 'no response received yet'
    while ($sw.Elapsed.TotalSeconds -lt $TimeoutSec) {
        if ($Proc -and $Proc.HasExited) { throw "process $($Proc.Id) exited with code $($Proc.ExitCode) before $Url answered (last: $last)" }
        try {
            $r = Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 5 -MaximumRedirection 0
            if ($r.StatusCode -eq 200) { return [math]::Round($sw.Elapsed.TotalSeconds, 1) }
            $last = "HTTP $($r.StatusCode)"
        } catch {
            # connection refused / 5xx while starting - keep polling until the deadline, but remember why
            $resp = $_.Exception.Response
            if ($resp) { $last = "HTTP $([int]$resp.StatusCode)" } else { $last = $_.Exception.Message }
        }
        Start-Sleep -Milliseconds 500
    }
    throw "timed out after $TimeoutSec s waiting for 200 from $Url (last: $last)"
}

function Start-Detached([string]$ExePath, [string]$ExeArgs, [string]$WorkDir, [string]$OutLog, [string]$ErrLog) {
    # Starts a long-lived program that does NOT keep the caller's stdin/stdout/stderr pipes open.
    # Start-Process (CreateProcess with handle inheritance) does: a caller that waits for end-of-output - an
    # agent tool, CI, `| tee` - would hang until the instance exits. Process.Start with UseShellExecute=true goes
    # through ShellExecuteEx, which does not inherit handles; stdout/stderr go to files through cmd.exe.
    # Returns the cmd.exe Process (the real program is its child).
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $env:ComSpec
    $psi.Arguments = '/S /C ""' + $ExePath + '" ' + $ExeArgs + ' > "' + $OutLog + '" 2> "' + $ErrLog + '" < NUL"'
    $psi.WorkingDirectory = $WorkDir
    $psi.UseShellExecute = $true
    $psi.WindowStyle = [System.Diagnostics.ProcessWindowStyle]::Hidden
    return [System.Diagnostics.Process]::Start($psi)
}

function Get-ListenerPid([string]$Address, [int]$ListenPort, [int]$ExpectedParentPid, [string]$ExpectedExe) {
    # PID of the single process LISTENING on Address:ListenPort; it must be a child of the cmd.exe we started and
    # run ExpectedExe. Throws otherwise (a foreign process answering is never accepted as "our" instance).
    $owner = @(Get-NetTCPConnection -LocalAddress $Address -LocalPort $ListenPort -State Listen -ErrorAction SilentlyContinue | Select-Object -ExpandProperty OwningProcess -Unique)
    if ($owner.Count -ne 1) { throw "${Address}:$ListenPort is held by PID(s) '$($owner -join ',')', expected exactly one (the process we started)" }
    $pi = Get-CimInstance -ClassName Win32_Process -Filter "ProcessId=$($owner[0])"
    if (-not $pi -or $pi.ParentProcessId -ne $ExpectedParentPid) { throw "${Address}:$ListenPort is held by PID $($owner[0]) whose parent is not the process we started (cmd.exe PID $ExpectedParentPid)" }
    if ($ExpectedExe -and ([string]$pi.ExecutablePath) -ine $ExpectedExe) { throw "PID $($owner[0]) runs '$($pi.ExecutablePath)', expected '$ExpectedExe'" }
    return [int]$owner[0]
}

function Get-DescendantPids([int]$RootPid) {
    # Every descendant of $RootPid (children, grandchildren ...), deepest first, from ONE snapshot of the process table.
    $all = @(Get-CimInstance -ClassName Win32_Process | Select-Object ProcessId, ParentProcessId)
    $found = New-Object System.Collections.Generic.List[int]
    $queue = New-Object System.Collections.Generic.Queue[int]
    $queue.Enqueue($RootPid)
    while ($queue.Count -gt 0) {
        $parent = $queue.Dequeue()
        foreach ($p in $all) {
            if ($p.ParentProcessId -eq $parent -and $p.ProcessId -ne $RootPid -and -not $found.Contains([int]$p.ProcessId)) {
                $found.Add([int]$p.ProcessId)
                $queue.Enqueue([int]$p.ProcessId)
            }
        }
    }
    $found.Reverse()
    return $found
}

function Stop-StartedTree($CmdProc, [string]$ExpectedExe) {
    # Stops EVERYTHING Start-Detached started: all descendants of our cmd.exe (by PID, deepest first), then the cmd.exe itself.
    # ($ExpectedExe is what the direct child is expected to be - the apphost / the interpreter; it is only named in messages: every
    # descendant of the cmd.exe WE launched is ours.) Termination is VERIFIED (CLAUDE.md section 3): the function only returns when every
    # PID it collected is gone; otherwise it stops the script with BLOCKED (exit 5) - nothing is retried or worked around.
    $targets = New-Object System.Collections.Generic.List[int]
    foreach ($id in (Get-DescendantPids $CmdProc.Id)) { $targets.Add([int]$id) }
    $targets.Add([int]$CmdProc.Id)
    foreach ($id in $targets) {
        if (Get-Process -Id $id -ErrorAction SilentlyContinue) {
            try { Stop-Process -Id $id -ErrorAction Stop }
            catch {
                # it may have exited between the check and the stop; anything still alive is verified below
                if (Get-Process -Id $id -ErrorAction SilentlyContinue) { throw }
            }
        }
    }
    $deadline = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $deadline) {
        $alive = @($targets | Where-Object { Get-Process -Id $_ -ErrorAction SilentlyContinue })
        if ($alive.Count -eq 0) { return }
        Start-Sleep -Milliseconds 200
    }
    $alive = @($targets | Where-Object { Get-Process -Id $_ -ErrorAction SilentlyContinue })
    if ($alive.Count -gt 0) {
        Stop-Blocked "the started process tree ($ExpectedExe) did not exit within 30 s (PID(s) $($alive -join ',')). Investigate it; do not rebuild or retry around this."
    }
}

function Write-EnvFile($Data) {
    $json = $Data | ConvertTo-Json -Depth 8
    [System.IO.File]::WriteAllText($EnvFile, $json + "`n", (New-Object System.Text.UTF8Encoding($false)))
}

# ------------------------------------------------------------------------------------------------------------------
# Prerequisites and argument validation (no side effects yet)
# ------------------------------------------------------------------------------------------------------------------
foreach ($tool in 'git', 'dotnet', 'python') {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) { throw "'$tool' is not on PATH" }
}
foreach ($f in $StopScript, $DbPy) {
    if (-not (Test-Path -LiteralPath $f)) { throw "required harness file missing: $f" }
}
if ($Mail -and -not (Test-Path -LiteralPath $MailPy)) { throw "required harness file missing: $MailPy" }
if ($KeepDb -and $CopyOnly) { throw '-KeepDb and -CopyOnly contradict each other (-CopyOnly makes a new copy).' }

$RepoRoot = [System.IO.Path]::GetFullPath(((Invoke-Git @('-C', $Harness, 'rev-parse', '--show-toplevel')) | Select-Object -First 1).Trim())

# Which commit is built and from where?
$BuildFull = $null
if ($Build) {
    if ($Build -notmatch '^[0-9A-Za-z][0-9A-Za-z._/-]*$') { throw "-Build '$Build' is not a plain revision" }
    $resolved = & git -C $RepoRoot rev-parse --verify --quiet "$Build^{commit}"
    if ($LASTEXITCODE -ne 0 -or -not $resolved) { throw "-Build '$Build' does not resolve to a commit in $RepoRoot" }
    $BuildFull = ($resolved | Select-Object -First 1).Trim()
    $Short = $BuildFull.Substring(0, 7)
    $SourceRoot = Join-Path $WtRoot $Short
    $PubDir = Join-Path $Temp (Get-LanePublishName -Lane $LaneNo -Short $Short)
    $BuildSha = $BuildFull
    $BuildDirty = $false
} else {
    $SourceRoot = $RepoRoot
    $PubDir = Join-Path $Temp (Get-LanePublishName -Lane $LaneNo)
    $BuildSha = ((Invoke-Git @('-C', $RepoRoot, 'rev-parse', 'HEAD')) | Select-Object -First 1).Trim()
    $BuildDirty = [bool]((Invoke-Git @('-C', $RepoRoot, 'status', '--porcelain')) | Select-Object -First 1)
}

# The source database (only needed when a new copy is made)
$SourceIsFrozen = $false
$SourceSha = $null
if (-not $KeepDb) {
    if ($SourceDb) {
        $SourceDb = [System.IO.Path]::GetFullPath($SourceDb)
        if (-not (Test-Path -LiteralPath $SourceDb)) { throw "-SourceDb not found: $SourceDb" }
        if ($SourceDb -ieq $DbPath) { throw '-SourceDb must not be the isolated instance database itself.' }
        foreach ($n in (Get-LaneNumbers)) {
            if ($SourceDb -ieq (Join-Path (Get-LaneConfig -Lane $n -Temp $Temp).db_dir 'app.db')) { throw "-SourceDb must not be the isolated instance database of lane $n." }
        }
        # HX-04 fix round 1: the dense performance data files belong to a lane (lane 1: %TEMP%\sm-notes-dense, lane N: %TEMP%\sm-notes-dense-lN); another lane
        # may regenerate or delete its folder at any time, so a lane starts only from its own files (or from files outside every lane's folder)
        $foreignDense = Get-ForeignDenseLane -Path $SourceDb -Lane $LaneNo -Temp $Temp
        if ($foreignDense -ne 0) { throw "-SourceDb $SourceDb lies in the dense data folder of lane $foreignDense; lane $LaneNo uses its own ($((Get-LaneConfig -Lane $LaneNo -Temp $Temp).dense_dir)) - make the file there with db.py backup." }
    } else {
        if (-not (Test-Path -LiteralPath $SnapshotJson)) { throw "No frozen snapshot recorded ($SnapshotJson). Run snapshot.ps1 first." }
        $rec = Get-Content -LiteralPath $SnapshotJson -Raw | ConvertFrom-Json
        $SourceDb = Join-Path $SnapshotDir $rec.snapshotFile
        if (-not (Test-Path -LiteralPath $SourceDb)) { throw "Frozen snapshot file missing: $SourceDb. Restore it or re-capture explicitly (snapshot.ps1 -Force) AND capture new goldens." }
        $SourceIsFrozen = $true
    }
    $SourceSha = Get-Sha256 $SourceDb
    if ($SourceIsFrozen -and $SourceSha -ne $rec.sha256) {
        throw "Frozen snapshot hash mismatch: file $SourceSha, recorded $($rec.sha256). Refusing to run on a drifted snapshot."
    }
} elseif (-not (Test-Path -LiteralPath $DbPath)) {
    throw "-KeepDb needs the existing isolated copy, but $DbPath does not exist."
}

# KeepDb continues the same data set: carry over the previous run's HMAC secret and source info.
$PrevEnv = $null
if ($KeepDb -and (Test-Path -LiteralPath $EnvFile)) {
    $PrevEnv = Get-Content -LiteralPath $EnvFile -Raw | ConvertFrom-Json
    if ($PrevEnv.PSObject.Properties['SM_DB'] -and ($PrevEnv.SM_DB -ine $DbPath)) { $PrevEnv = $null }
}

# ------------------------------------------------------------------------------------------------------------------
# Step 1: stop the previous isolated instance (by PID, after the path check)
# ------------------------------------------------------------------------------------------------------------------
Write-Host "[1/6] Stopping any previous isolated instance on ${Addr}:$Port$LaneTag ..."
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File $StopScript -Lane $LaneNo -Quiet
$stopExit = $LASTEXITCODE
if ($stopExit -ne 0) {
    Write-Host "Aborting: stop_isolated.ps1 exited with $stopExit (see its message above). Nothing was killed that is not ours."
    exit $stopExit
}

# ------------------------------------------------------------------------------------------------------------------
# Step 2: publish the selected build into a folder no process uses
# ------------------------------------------------------------------------------------------------------------------
if ($Build) {
    if (Test-Path -LiteralPath $SourceRoot) {
        $head = ((Invoke-Git @('-C', $SourceRoot, 'rev-parse', 'HEAD')) | Select-Object -First 1).Trim()
        if ($head -ne $BuildFull) { throw "$SourceRoot is at $head, not $BuildFull. Remove it with stop_isolated.ps1 -RemoveWorktrees." }
        if ((Invoke-Git @('-C', $SourceRoot, 'status', '--porcelain')) | Select-Object -First 1) {
            throw "$SourceRoot has local changes; remove it with stop_isolated.ps1 -RemoveWorktrees and run again."
        }
    } else {
        New-Item -ItemType Directory -Force -Path $WtRoot | Out-Null
        Write-Host "[2/6] Checking out $Short into $SourceRoot (git worktree add --detach) ..."
        Invoke-Git @('-C', $RepoRoot, 'worktree', 'add', '--quiet', '--detach', $SourceRoot, $BuildFull) | Out-Null
    }
}

Write-Host "[2/6] Publishing $($BuildSha.Substring(0, 7))$(if ($BuildDirty) { ' (+uncommitted changes)' }) from $SourceRoot -> $PubDir"
# a lane deletes and rebuilds ONLY a publish folder of its own lane (by construction; this proves it before anything is removed)
if (((Split-Path -Parent $PubDir).TrimEnd('\') -ine $Temp) -or -not (Test-LanePublishDirName -Name (Split-Path -Leaf $PubDir) -Lane $LaneNo)) {
    throw "internal error: $PubDir is not a publish folder of lane $LaneNo - nothing was removed"
}
Remove-PathStrict $PubDir
New-Item -ItemType Directory -Force -Path $LogDir | Out-Null
$pubLog = Join-Path $LogDir ('publish_' + $BuildSha.Substring(0, 7) + '.log')
$pubErr = Join-Path $LogDir ('publish_' + $BuildSha.Substring(0, 7) + '.err.log')
$swPub = [System.Diagnostics.Stopwatch]::StartNew()
$publish = Start-Process -FilePath 'dotnet' `
    -ArgumentList @('publish', 'ShiftManager.csproj', '-c', 'Release', '-o', "`"$PubDir`"", '--nologo', '-v:minimal', '-nodeReuse:false', '-p:UseSharedCompilation=false') `
    -WorkingDirectory $SourceRoot -NoNewWindow -Wait -PassThru `
    -RedirectStandardOutput $pubLog -RedirectStandardError $pubErr
if ($publish.ExitCode -ne 0) {
    Write-Host "dotnet publish failed (exit $($publish.ExitCode)). Last lines of $pubLog :"
    Get-Content -LiteralPath $pubLog -Tail 25 | ForEach-Object { Write-Host "  $_" }
    if (Select-String -LiteralPath $pubLog, $pubErr -Pattern 'being used by another process|locked|MSB3027|MSB3021' -Quiet) {
        Stop-Blocked 'the publish reported a locked file / file in use.'
    }
    throw "publish failed - see $pubLog"
}
$AppExe = Join-Path $PubDir 'ShiftManager.exe'
if (-not (Test-Path -LiteralPath $AppExe)) { throw "publish succeeded but $AppExe (the apphost) does not exist" }
Write-Host ("      published in {0:N0} s" -f $swPub.Elapsed.TotalSeconds)

# ------------------------------------------------------------------------------------------------------------------
# Step 3: fresh database copy (online backup API), unless -KeepDb
# ------------------------------------------------------------------------------------------------------------------
New-Item -ItemType Directory -Force -Path $DbDir, $BackupDir, $EvidRoot, $LogDir | Out-Null
if ($KeepDb) {
    Write-Host "[3/6] -KeepDb: keeping the existing copy $DbPath"
} else {
    Write-Host "[3/6] Fresh copy of $SourceDb -> $DbPath (online backup)"
    foreach ($f in @($DbPath, "$DbPath-wal", "$DbPath-shm")) { Remove-PathStrict $f }
    $copyOut = & python $DbPy backup $SourceDb $DbPath
    if ($LASTEXITCODE -ne 0) { throw "database copy failed (db.py backup exit $LASTEXITCODE) - aborting" }
    Write-Host "      $copyOut"
}

# Secret for ApiKeyHmacSecret: one per run (reused with -KeepDb so keys created earlier still authenticate).
if ($PrevEnv -and $PrevEnv.PSObject.Properties['hmacSecret'] -and $PrevEnv.hmacSecret) {
    $HmacSecret = [string]$PrevEnv.hmacSecret
} else {
    $bytes = New-Object byte[] 32
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
    $HmacSecret = [Convert]::ToBase64String($bytes)
}
if ($KeepDb -and $PrevEnv) {
    if ($PrevEnv.PSObject.Properties['sourceSha256']) { $SourceSha = $PrevEnv.sourceSha256 }
    if ($PrevEnv.PSObject.Properties['sourceIsFrozenSnapshot']) { $SourceIsFrozen = [bool]$PrevEnv.sourceIsFrozenSnapshot }
    if ($PrevEnv.PSObject.Properties['sourceDb']) { $SourceDb = $PrevEnv.sourceDb }
}

$ConnectionString = "Data Source=$DbPath"
$base = [ordered]@{
    SM_BASE                = $BaseUrl
    SM_DB                  = $DbPath
    SM_EVID                = $EvidRoot
    pid                    = $null
    running                = $false
    buildSha               = $BuildSha
    buildDirty             = $BuildDirty
    buildRef               = if ($Build) { $Build } else { 'current checkout' }
    publishDir             = $PubDir
    environment            = $Environment
    connectionString       = $ConnectionString
    backupDirectory        = $BackupDir
    hmacSecret             = $HmacSecret
    sourceDb               = if ($SourceDb) { $SourceDb } else { $null }
    sourceSha256           = $SourceSha
    sourceIsFrozenSnapshot = $SourceIsFrozen
    keepDb                 = [bool]$KeepDb
    mail                   = $null
    startedAt              = $null
    startupSeconds         = $null
    logOut                 = $null
    logErr                 = $null
}
if ($LaneNo -ne 1) { $base['lane'] = $LaneNo }   # lane 1's env file stays exactly as it was; absent 'lane' means lane 1

if ($CopyOnly) {
    Write-EnvFile $base
    Write-Host '[4/6] -CopyOnly: copy made, instance not started.'
    Write-Host "      SM_DB = $DbPath  (recorded in $EnvFile with running=false)"
    exit 0
}

# ------------------------------------------------------------------------------------------------------------------
# Mail sink (optional)
# ------------------------------------------------------------------------------------------------------------------
$mailInfo = $null
$sinkCmd = $null
$pythonExe = $null
if ($Mail) {
    if (@(Get-NetTCPConnection -LocalPort $MailPort -State Listen -ErrorAction SilentlyContinue).Count -gt 0) {
        throw "mail sink port $MailPort is already in use by another program"
    }
    $sinkOut = Join-Path $EvidRoot ('mail_sink_' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.jsonl')
    $pythonExe = (Get-Command python -ErrorAction Stop).Source
    $sinkOutLog = Join-Path $LogDir 'mail_sink.out.log'
    $sinkErrLog = Join-Path $LogDir 'mail_sink.err.log'
    $sinkCmd = Start-Detached $pythonExe ('"' + $MailPy + '" --out "' + $sinkOut + '" --port ' + $MailPort) $Harness $sinkOutLog $sinkErrLog
    try {
        [void](Wait-HttpOk "http://${Addr}:$MailPort/health" 30 $sinkCmd)
        $sinkPid = Get-ListenerPid $Addr $MailPort $sinkCmd.Id $pythonExe
    } catch {
        Stop-StartedTree $sinkCmd $pythonExe
        throw
    }
    $mailInfo = [ordered]@{
        pid         = $sinkPid
        port        = $MailPort
        apiUrl      = "http://${Addr}:$MailPort/v1/mail/send"
        apiKey      = 'qa-sink-key'
        fromAddress = 'qa-noreply@sm-notes.test'
        out         = $sinkOut
    }
    Write-Host "      mail sink PID $sinkPid on port $MailPort -> $sinkOut"
    $base['mail'] = $mailInfo
    Write-EnvFile $base   # so stop_isolated.ps1 can find the sink even if the instance fails to start
}

# ------------------------------------------------------------------------------------------------------------------
# Step 4: start the apphost
# ------------------------------------------------------------------------------------------------------------------
Write-Host "[4/6] Starting $AppExe ($Environment) on $BaseUrl$LaneTag ..."
foreach ($v in 'ASPNETCORE_URLS', 'DOTNET_ENVIRONMENT', 'urls') { [Environment]::SetEnvironmentVariable($v, $null, 'Process') }
$childEnv = [ordered]@{
    ASPNETCORE_ENVIRONMENT    = $Environment
    ConnectionStrings__Default = $ConnectionString
    Backup__Directory         = $BackupDir
    ApiKeyHmacSecret          = $HmacSecret
    EnableHttpsRedirection    = 'false'
}
if ($mailInfo) {
    $childEnv['Email__Enabled'] = 'true'
    $childEnv['Email__ApiUrl'] = $mailInfo.apiUrl
    $childEnv['Email__ApiKey'] = $mailInfo.apiKey
    $childEnv['Email__FromAddress'] = $mailInfo.fromAddress
} else {
    $childEnv['Email__Enabled'] = 'false'
}
foreach ($k in $childEnv.Keys) { [Environment]::SetEnvironmentVariable($k, [string]$childEnv[$k], 'Process') }

$outLog = Join-Path $LogDir 'instance.out.log'
$errLog = Join-Path $LogDir 'instance.err.log'
$startedUtc = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
try {
    $proc = Start-Detached $AppExe "--urls $BaseUrl" $PubDir $outLog $errLog
} finally {
    foreach ($k in $childEnv.Keys) { [Environment]::SetEnvironmentVariable($k, $null, 'Process') }
}

# ------------------------------------------------------------------------------------------------------------------
# Step 5: wait for /Auth/Login = 200
# ------------------------------------------------------------------------------------------------------------------
Write-Host "[5/6] Waiting for $BaseUrl/Auth/Login (timeout $StartupTimeoutSec s) ..."
$swStartup = [System.Diagnostics.Stopwatch]::StartNew()
try {
    $startupSec = Wait-HttpOk "$BaseUrl/Auth/Login" $StartupTimeoutSec $proc
} catch {
    Write-Host "Start-up failed after $([math]::Round($swStartup.Elapsed.TotalSeconds, 1)) s (-StartupTimeoutSec was $StartupTimeoutSec; raise it on a loaded machine): $($_.Exception.Message)"
    Write-Host "Last lines of $errLog :"
    if (Test-Path -LiteralPath $errLog) { Get-Content -LiteralPath $errLog -Tail 20 | ForEach-Object { Write-Host "  $_" } }
    Write-Host "Last lines of $outLog :"
    if (Test-Path -LiteralPath $outLog) { Get-Content -LiteralPath $outLog -Tail 20 | ForEach-Object { Write-Host "  $_" } }
    Stop-StartedTree $proc $AppExe
    if ($sinkCmd) { Stop-StartedTree $sinkCmd $pythonExe }   # the optional mail sink is ours too: stop it the same verified way
    exit 6
}

# The process that answers must be the one we started (child of our cmd.exe), listening on exactly the lane's address (127.0.0.1:5199 / :5198).
try {
    $instancePid = Get-ListenerPid $Addr $Port $proc.Id $AppExe
} catch {
    Write-Host "ABORT: $($_.Exception.Message)"
    Stop-StartedTree $proc $AppExe   # what answers is not (only) ours: stop what we started, verified, before exiting
    if ($sinkCmd) { Stop-StartedTree $sinkCmd $pythonExe }
    exit 6
}

# ------------------------------------------------------------------------------------------------------------------
# Step 6: record the environment
# ------------------------------------------------------------------------------------------------------------------
$base['pid'] = $instancePid
$base['running'] = $true
$base['mail'] = $mailInfo
$base['startedAt'] = $startedUtc
$base['startupSeconds'] = $startupSec
$base['logOut'] = $outLog
$base['logErr'] = $errLog
Write-EnvFile $base

Write-Host "[6/6] Ready.$LaneTag"
Write-Host "      SM_BASE=$BaseUrl  PID=$instancePid  env=$Environment  build=$($BuildSha.Substring(0, 7))$(if ($BuildDirty) { '+dirty' })  startup=${startupSec}s"
Write-Host "      SM_DB=$DbPath"
Write-Host "      env file: $EnvFile"
exit 0
