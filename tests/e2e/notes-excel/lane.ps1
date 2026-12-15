<#
.SYNOPSIS
  Lane table of the notes-excel E2E harness (HX-04) - the PowerShell mirror of lane.py. Dot-sourced by run_isolated.ps1 and stop_isolated.ps1.

.DESCRIPTION
  Only functions are defined here (no side effects when dot-sourced):

    Get-LaneNumbers                                                            -> 1, 2, 3, 4, 5 (the lanes that exist; every loop over lanes uses this)
    Resolve-LaneNumber    -Requested <-Lane value> -FromEnv <$env:SM_LANE>   -> 1..5 (no lane = 1; the two must agree; anything else throws)
    Get-LaneConfig        -Lane <1..5> -Temp <%TEMP%>                          -> ordered table: ports, folders, env file (same keys as lane.py)
    Get-LanePublishName   -Lane <1..5> [-Short <sha7>]                         -> sm-notes-pub[-<sha>][-lN]
    Test-LanePublishDirName / Test-LanePublishExe                              -> "does this ShiftManager.exe belong to THIS lane?"
    Get-ForeignDenseLane  -Path <file> -Lane <1..5> -Temp <%TEMP%>             -> the OTHER lane whose dense-data folder holds the file, else 0
    Invoke-LaneDump       -CasesFile <json>                                    -> JSON used by `python lane.py --selftest` to prove parity with lane.py

  Lane 1 = 127.0.0.1:5199 (mail 5299), unsuffixed %TEMP% folders: exactly what the scripts used before HX-04.
  Lane 2 = 127.0.0.1:5198 (mail 5298), the same names with the suffix -l2. Lanes 3-5 (PT-S0): 5197 / 5297 -l3, 5196 / 5296 -l4, 5195 / 5295 -l5
  (lane N: app port 5200-N, mail sink 5300-N, suffix -lN). A port is never free-form: it comes from the lane.
  Keep this file plain ASCII (Windows PowerShell 5.1 reads BOM-less files in the ANSI code page).
#>

function Get-LaneNumbers {
    return @(1, 2, 3, 4, 5)
}

function Resolve-LaneNumber {
    param([string]$Requested, [string]$FromEnv)
    $req = $null
    if (-not [string]::IsNullOrWhiteSpace($Requested)) { $req = $Requested.Trim() }
    $envLane = $null
    if (-not [string]::IsNullOrWhiteSpace($FromEnv)) { $envLane = $FromEnv.Trim() }
    if (($null -ne $req) -and ($null -ne $envLane) -and ($req -ne $envLane)) {
        throw "lane '$req' was requested but SM_LANE='$envLane' is set - they must agree (unset SM_LANE or repeat the same lane)"
    }
    $chosen = '1'
    if ($null -ne $req) { $chosen = $req } elseif ($null -ne $envLane) { $chosen = $envLane }
    if ($chosen -cnotmatch '^[1-5]\z') { throw "lane must be 1, 2, 3, 4 or 5, got '$chosen' (only lanes 1-5 exist)" }
    return [int]$chosen
}

function Get-LaneConfig {
    # Keys are the same snake_case names lane.py's LaneSpec uses (lane.py --selftest compares the two tables).
    param([int]$Lane, [string]$Temp)
    if ((Get-LaneNumbers) -notcontains $Lane) { throw "lane must be 1, 2, 3, 4 or 5, got '$Lane' (only lanes 1-5 exist)" }
    # lane N: app port 5200-N, mail sink port 5300-N, suffix -lN (lane 1 has no suffix: exactly what the scripts always used)
    $suffix = ''
    if ($Lane -ne 1) { $suffix = "-l$Lane" }
    $port = 5200 - $Lane
    $mailPort = 5300 - $Lane
    $dbDir = Join-Path $Temp ('sm-notes-db' + $suffix)
    return [ordered]@{
        lane       = $Lane
        suffix     = $suffix
        host       = '127.0.0.1'
        port       = $port
        mail_port  = $mailPort
        base       = "http://127.0.0.1:$port"
        db_dir     = $dbDir
        backup_dir = (Join-Path $dbDir 'backups')
        env_file   = (Join-Path $Temp ("sm-notes-env$suffix.json"))
        evid_root  = (Join-Path $Temp ('sm-notes-evid' + $suffix))
        log_dir    = (Join-Path $Temp ('sm-notes-logs' + $suffix))
        wt_root    = (Join-Path $Temp ('sm-notes-wt' + $suffix))
        dense_dir  = (Join-Path $Temp ('sm-notes-dense' + $suffix))
    }
}

function Get-ForeignDenseLane {
    # 0 = the path is not inside the dense-data folder of ANOTHER lane; otherwise that lane's number. A lane starts only from its own dense data
    # files (or from files outside both folders): the other lane may regenerate or delete its folder at any time. Mirror of lane.py foreign_dense_lane.
    param([string]$Path, [int]$Lane, [string]$Temp)
    if ([string]::IsNullOrWhiteSpace($Path)) { return 0 }
    $full = [System.IO.Path]::GetFullPath($Path).TrimEnd('\')
    foreach ($n in (Get-LaneNumbers)) {
        if ($n -eq $Lane) { continue }
        $folder = (Get-LaneConfig -Lane $n -Temp $Temp).dense_dir.TrimEnd('\')
        if (($full -ieq $folder) -or $full.StartsWith($folder + '\', [System.StringComparison]::OrdinalIgnoreCase)) { return $n }
    }
    return 0
}

function Get-LanePublishName {
    # sm-notes-pub (current checkout) / sm-notes-pub-<sha7> (-Build <sha>), plus -lN on lanes 2-5.
    param([int]$Lane, [string]$Short)
    $suffix = ''
    if ($Lane -ne 1) { $suffix = "-l$Lane" }
    if ([string]::IsNullOrEmpty($Short)) { return ('sm-notes-pub' + $suffix) }
    return ('sm-notes-pub-' + $Short + $suffix)
}

function Test-LanePublishDirName {
    # Lanes 2-5: exactly sm-notes-pub[-<7 hex>]-lN. Lane 1: what it always accepted (sm-notes-pub*) EXCEPT the publish folder of lanes 2-5.
    param([string]$Name, [int]$Lane)
    $m = [regex]::Match($Name, '^sm-notes-pub(-[0-9a-f]{7})?-l([2-5])$', [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
    if ($Lane -ne 1) { return ($m.Success -and ([int]$m.Groups[2].Value -eq $Lane)) }
    return (($Name -like 'sm-notes-pub*') -and (-not $m.Success))
}

function Test-LanePublishExe {
    # True only for <Temp>\<this lane's publish folder>\ShiftManager.exe - the one proof of ownership a stop script accepts for a listener.
    param([string]$Path, [int]$Lane, [string]$Temp)
    if (-not $Path) { return $false }
    $full = [System.IO.Path]::GetFullPath($Path)
    if ((Split-Path -Leaf $full) -ine 'ShiftManager.exe') { return $false }
    $dir = Split-Path -Parent $full
    $parent = (Split-Path -Parent $dir).TrimEnd('\')
    if ($parent -ine $Temp) { return $false }
    return (Test-LanePublishDirName -Name (Split-Path -Leaf $dir) -Lane $Lane)
}

function Invoke-LaneDump {
    param([string]$CasesFile)
    $cases = Get-Content -LiteralPath $CasesFile -Raw | ConvertFrom-Json
    $temp = [string]$cases.temp
    $lanes = [ordered]@{}
    foreach ($n in (Get-LaneNumbers)) { $lanes[[string]$n] = Get-LaneConfig -Lane $n -Temp $temp }
    $publish = New-Object System.Collections.Generic.List[object]
    foreach ($c in $cases.publish) { $publish.Add([bool](Test-LanePublishDirName -Name ([string]$c[1]) -Lane ([int]$c[0]))) }
    $exe = New-Object System.Collections.Generic.List[object]
    foreach ($c in $cases.exe) { $exe.Add([bool](Test-LanePublishExe -Path ([string]$c[1]) -Lane ([int]$c[0]) -Temp $temp)) }
    $resolve = New-Object System.Collections.Generic.List[object]
    foreach ($c in $cases.resolve) {
        try { $resolve.Add((Resolve-LaneNumber -Requested ([string]$c[0]) -FromEnv ([string]$c[1]))) }
        catch { $resolve.Add($null) }
    }
    $dense = New-Object System.Collections.Generic.List[object]
    foreach ($c in $cases.dense) { $dense.Add([int](Get-ForeignDenseLane -Path ([string]$c[1]) -Lane ([int]$c[0]) -Temp $temp)) }
    $out = [ordered]@{ lanes = $lanes; publish = $publish; exe = $exe; resolve = $resolve; dense = $dense }
    Write-Output ($out | ConvertTo-Json -Depth 6 -Compress)
}
