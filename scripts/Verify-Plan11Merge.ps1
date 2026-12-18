<#
.SYNOPSIS
  Read-only verifier for the plan-11 merge (colours, audit, tabs + T0). Automates recipes 8.1-8.5 and 8.7-8.9
  of docs/notes-excel/07_PLAYTEST_FIXES/14_MERGE_LEDGER_PLAN11.md. It changes nothing in the repository.

.PARAMETER Base
  The tip before the first plan-11 merge (the post-Justice base, e.g. 2829c15 or the Justice closeout tip).
.PARAMETER Final
  The tip to verify (default HEAD).
.PARAMETER Repo
  The repository root (default: the current directory).
.PARAMETER PlanTips
  Branch tips (sha or branch name) that must each be an ancestor of Final: the plan-11 batch branches
  (ne/test-parallel, ne/colour-blueprints, ne/audit-d27, ne/tabs-editor, ne/colour-paint, ne/audit-capture-core,
  ne/audit-capture-bulk-viewer, ne/tabs-roster). A name that does not exist is reported as SKIP.
.PARAMETER MergeMatch
  A regex matched against merge-commit subjects to find the plan-11 merges (default 'plan 11').
.PARAMETER RunTests
  Also run recipe 8.6 (build, serialized xUnit, Node). Slow (about 30-45 minutes).
.PARAMETER ExpectedXunit
  With -RunTests: the passed count that must match exactly.
.PARAMETER ExpectedNode
  With -RunTests: the Node passed count that must match exactly.

.EXAMPLE
  scripts\Verify-Plan11Merge.ps1 -Base 2829c15 -Final notes-excel -PlanTips ne/colour-blueprints,ne/audit-d27,ne/tabs-editor
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Base,
    [string] $Final = 'HEAD',
    [string] $Repo = (Get-Location).Path,
    [string[]] $PlanTips = @(),
    [string] $MergeMatch = 'plan 11',
    [switch] $RunTests,
    [int] $ExpectedXunit = 0,
    [int] $ExpectedNode = 0
)

Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'

$script:Fail = 0
$script:Warn = 0
function GitRun { $o = & git -C $Repo @args 2>&1; if ($LASTEXITCODE -ne 0) { throw "git $($args -join ' ') failed: $o" }; return $o }
function GitOk { & git -C $Repo @args 2>&1 | Out-Null; return ($LASTEXITCODE -eq 0) }
function Report([string] $Level, [string] $Recipe, [string] $Text) {
    if ($Level -eq 'FAIL') { $script:Fail++ } elseif ($Level -eq 'WARN') { $script:Warn++ }
    $color = switch ($Level) { 'PASS' { 'Green' } 'FAIL' { 'Red' } 'WARN' { 'Yellow' } default { 'Gray' } }
    Write-Host ('{0,-5} {1,-5} {2}' -f $Level, $Recipe, $Text) -ForegroundColor $color
}

# -File passes 'a,b,c' as ONE string: split it
$PlanTips = @($PlanTips | ForEach-Object { $_ -split ',' } | Where-Object { $_ })

$baseSha = (GitRun rev-parse --verify "$Base^{commit}") | Select-Object -First 1
$finalSha = (GitRun rev-parse --verify "$Final^{commit}") | Select-Object -First 1
Write-Host "Plan-11 merge verification: BASE $($baseSha.Substring(0,9))  FINAL $($finalSha.Substring(0,9))  repo $Repo"
if (-not (GitOk merge-base --is-ancestor $baseSha $finalSha)) { Report FAIL '8.1' 'BASE is not an ancestor of FINAL'; exit 1 }

# ---- 8.1 every plan-11 batch is in, once, as a --no-ff merge
$merges = @(GitRun log --first-parent --merges --format='%H|%h|%s' "$baseSha..$finalSha" | Where-Object { $_ })
$planMerges = @($merges | Where-Object { ($_ -split '\|', 3)[2] -match $MergeMatch })
Report INFO '8.1' ("{0} first-parent merge(s) on BASE..FINAL, {1} match '{2}'" -f $merges.Count, $planMerges.Count, $MergeMatch)
foreach ($m in $planMerges) { $p = $m -split '\|', 3; Report INFO '8.1' ("  {0} {1}" -f $p[1], $p[2].Substring(0, [Math]::Min(100, $p[2].Length))) }
foreach ($tip in $PlanTips) {
    if (-not (GitOk rev-parse --verify --quiet "$tip^{commit}")) { Report WARN '8.1' "branch/tip '$tip' does not exist here (SKIP)"; continue }
    if (GitOk merge-base --is-ancestor $tip $finalSha) { Report PASS '8.1' "$tip is contained in FINAL" } else { Report FAIL '8.1' "$tip is NOT contained in FINAL (batch missing)" }
}
if ($PlanTips.Count -eq 0) { Report WARN '8.1' 'no -PlanTips given: only the merge list above was checked' }

# ---- 8.2 / 8.8 forbidden paths per plan-11 merge
$forbidden = @('wwwroot/css/calendar.css', 'wwwroot/css/components.css', 'Pages/Admin/Users.cshtml', 'Pages/Admin/Users.cshtml.cs', 'Migrations', 'Data/SeedData/GrantTypeSeed.cs', 'FinalProductPublish')
$bad = 0
foreach ($m in $planMerges) {
    $p = $m -split '\|', 3
    $files = @(GitRun diff --name-only "$($p[0])^1" $p[0] -- @forbidden | Where-Object { $_ })
    if ($files.Count -gt 0) { $bad++; Report FAIL '8.2' ("merge {0} touches forbidden path(s): {1}" -f $p[1], ($files -join ', ')) }
}
if ($bad -eq 0) { Report PASS '8.2' ("no plan-11 merge touches calendar.css, components.css, Users.cshtml(.cs), Migrations, GrantTypeSeed or FinalProductPublish ({0} merges checked)" -f $planMerges.Count) }
Report INFO '8.8' 'plan 11 has no migration and no grant; the other sessions (hometype adds one migration) are outside the merges checked above'

# ---- 8.3 attribution lines and build artefacts
$attr = @(GitRun log "$baseSha..$finalSha" -i --grep='co-authored-by' --grep='generated with' --format='%h %s' | Where-Object { $_ })
if ($attr.Count -eq 0) { Report PASS '8.3' 'no attribution lines in any commit on BASE..FINAL' } else { Report FAIL '8.3' ("attribution line(s): " + ($attr -join ' | ')) }
$art = @(GitRun diff --name-only $baseSha $finalSha | Where-Object { $_ -match 'packages/.*\.(zip|sha256)$|packages\.lock\.json$' })
if ($art.Count -eq 0) { Report PASS '8.3' 'no packages zip/sha256 or packages.lock.json in BASE..FINAL' } else { Report FAIL '8.3' ("artefact(s): " + ($art -join ', ')) }

# ---- 8.4 justice.css stays dead
$jc = @(GitRun ls-tree -r --name-only $finalSha -- wwwroot/css/justice.css | Where-Object { $_ })
if ($jc.Count -eq 0) { Report PASS '8.4' 'wwwroot/css/justice.css is not tracked on FINAL' } else { Report FAIL '8.4' 'wwwroot/css/justice.css exists on FINAL' }
$refs = @(& git -C $Repo grep -n 'justice\.css' $finalSha -- Pages wwwroot ':!wwwroot/lib' 2>$null | Where-Object { $_ })
if ($refs.Count -eq 0) { Report PASS '8.4' 'no page or asset references justice.css' } else { Report FAIL '8.4' ("references: " + ($refs | Select-Object -First 3) -join ' | ') }

# ---- 8.5 resx parity (EN = HE) and no new Hebrew value with the word for "company" (it is "desk")
function Read-Resx([string] $Sha, [string] $Path) {
    $text = & git -C $Repo show "${Sha}:$Path" 2>$null
    if ($LASTEXITCODE -ne 0) { return $null }
    $xml = [xml](($text -join "`n").TrimStart([char]0xFEFF))
    $h = @{}
    foreach ($d in $xml.root.data) { $v = ''; if ($d.value) { $v = [string]$d.value }; $h[[string]$d.name] = $v }
    return , $h
}
$en = Read-Resx $finalSha 'Resources/SharedResources.resx'
$he = Read-Resx $finalSha 'Resources/SharedResources.he-IL.resx'
if ($null -eq $en -or $null -eq $he) { Report FAIL '8.5' 'cannot read the resx pair on FINAL' }
else {
    $enOnly = @($en.Keys | Where-Object { -not $he.ContainsKey($_) })
    $heOnly = @($he.Keys | Where-Object { -not $en.ContainsKey($_) })
    $enDup = @(GitRun show "${finalSha}:Resources/SharedResources.resx") | Select-String -Pattern '<data name="([^"]+)"' -AllMatches | ForEach-Object { $_.Matches } | ForEach-Object { $_.Groups[1].Value } | Group-Object | Where-Object Count -gt 1
    $heDup = @(GitRun show "${finalSha}:Resources/SharedResources.he-IL.resx") | Select-String -Pattern '<data name="([^"]+)"' -AllMatches | ForEach-Object { $_.Matches } | ForEach-Object { $_.Groups[1].Value } | Group-Object | Where-Object Count -gt 1
    Report INFO '8.5' ("EN keys {0}, HE keys {1}" -f $en.get_Count(), $he.get_Count())
    if ($enOnly.Count -eq 0 -and $heOnly.Count -eq 0) { Report PASS '8.5' 'EN and HE key sets are identical' } else { Report FAIL '8.5' ("EN-only: {0}; HE-only: {1}" -f (($enOnly | Select-Object -First 8) -join ', '), (($heOnly | Select-Object -First 8) -join ', ')) }
    if (@($enDup).Count -eq 0 -and @($heDup).Count -eq 0) { Report PASS '8.5' 'no duplicate key names in either file' } else { Report FAIL '8.5' ("duplicate names: " + ((@($enDup) + @($heDup)) | ForEach-Object { $_.Name } | Select-Object -First 8) -join ', ') }
    $heBase = Read-Resx $baseSha 'Resources/SharedResources.he-IL.resx'
    $enBase = Read-Resx $baseSha 'Resources/SharedResources.resx'
    if ($null -ne $heBase) {
        $lost = @($heBase.Keys | Where-Object { -not $he.ContainsKey($_) })
        if ($lost.Count -eq 0) { Report PASS '8.5' 'no Hebrew key present on BASE is missing on FINAL' } else { Report FAIL '8.5' ("keys lost since BASE: " + (($lost | Select-Object -First 8) -join ', ')) }
        # The Hebrew word for "company" (U+05D7 U+05D1 U+05E8 U+05D4 / ...U+05D5 U+05EA) must not appear: the app says "desk" (U+05D3 U+05E1 U+05E7). \u escapes keep this file ASCII (Windows PowerShell 5.1 reads BOM-less files as ANSI).
        $companyWord = (-join [char[]]@(0x5D7,0x5D1,0x5E8,0x5D4)) + '|' + (-join [char[]]@(0x5D7,0x5D1,0x5E8,0x5D5,0x5EA))
        $company = @($he.Keys | Where-Object { (-not $heBase.ContainsKey($_) -or $heBase[$_] -ne $he[$_]) -and $he[$_] -match $companyWord })
        if ($company.Count -eq 0) { Report PASS '8.5' 'no new or changed Hebrew value uses the Hebrew word for "company" (the app says desk)' } else { Report WARN '8.5' ("new/changed Hebrew values with the word for company: " + (($company | Select-Object -First 8) -join ', ')) }
        $same = @($he.Keys | Where-Object { $en.ContainsKey($_) -and -not $heBase.ContainsKey($_) -and $he[$_] -ceq $en[$_] -and $he[$_] -match '[A-Za-z]{4,}' -and $he[$_] -notmatch '\{[0-9]\}$' })
        if ($same.Count -gt 0) { Report WARN '8.5' ("{0} new key(s) whose Hebrew text equals the English text (untranslated?): {1}" -f $same.Count, (($same | Select-Object -First 8) -join ', ')) }
    }
}

# ---- 8.7 switch-off byte pins: report any change to the pin test files since BASE
$pinChanged = @(GitRun diff --name-only $baseSha $finalSha -- ShiftManager.Tests | Where-Object { $_ -match 'CalendarGridSwitchOffPin|LegacyNote.*SwitchOffPin|OnCallSwitchOffPin|ShiftsDeskHideSwitchOffPin|LocalizationScriptSwitchTests' })
if ($pinChanged.Count -eq 0) { Report PASS '8.7' 'no switch-off pin test file changed since BASE' }
else {
    Report WARN '8.7' ("pin test file(s) changed since BASE: " + ($pinChanged -join ', ') + ' - only an intended re-capture is acceptable (e.g. LocalizationScriptSwitchTests PinHebrew after the tab-gap-8 wording); judge each diff')
}

# ---- 8.9 nothing pushed
if (GitOk rev-parse --verify --quiet 'origin/excel-notes') {
    $unpushed = @(GitRun log --oneline "origin/excel-notes..$finalSha" | Where-Object { $_ })
    Report INFO '8.9' ("{0} commit(s) on FINAL are not on origin/excel-notes (the owner or the last session pushes)" -f $unpushed.Count)
}
else { Report INFO '8.9' 'origin/excel-notes is not known locally (fetch to check)' }

# ---- 8.10 overlap spot checks are manual
Report INFO '8.10' 'manual: for each hot file in ledger section 2, grep FINAL for one signature from each side (plan 11 and hometype) and run that side''s focused tests'

# ---- 8.6 tests (optional, slow)
if ($RunTests) {
    Push-Location $Repo
    try {
        & dotnet build -c Release -nologo -v:minimal | Out-Host
        if ($LASTEXITCODE -ne 0) { Report FAIL '8.6' 'dotnet build failed' }
        else {
            $out = & dotnet test --no-build -c Release -nologo -- xUnit.ParallelizeTestCollections=false xUnit.MaxParallelThreads=1 2>&1
            $line = $out | Select-String -Pattern 'Passed!|Failed!' | Select-Object -Last 1
            Report INFO '8.6' ("xUnit: " + $line)
            if ($line -and $line.ToString() -match 'Failed:\s+(\d+).*Passed:\s+(\d+).*Total:\s+(\d+)') {
                $f = [int]$Matches[1]; $p = [int]$Matches[2]
                if ($f -ne 0) { Report FAIL '8.6' "xUnit failures: $f" }
                elseif ($ExpectedXunit -gt 0 -and $p -ne $ExpectedXunit) { Report FAIL '8.6' "xUnit passed $p, expected $ExpectedXunit (a stale assembly can pass: check the count)" }
                else { Report PASS '8.6' "xUnit passed $p, 0 failed" }
            }
            else { Report FAIL '8.6' 'could not read the xUnit summary' }
            $node = & node --test tests/js/ 2>&1
            $np = ($node | Select-String -Pattern '^# pass (\d+)' | Select-Object -Last 1)
            $nf = ($node | Select-String -Pattern '^# fail (\d+)' | Select-Object -Last 1)
            if ($np -and $nf) {
                $npass = [int]$np.Matches[0].Groups[1].Value; $nfail = [int]$nf.Matches[0].Groups[1].Value
                if ($nfail -ne 0) { Report FAIL '8.6' "Node failures: $nfail" }
                elseif ($ExpectedNode -gt 0 -and $npass -ne $ExpectedNode) { Report FAIL '8.6' "Node passed $npass, expected $ExpectedNode" }
                else { Report PASS '8.6' "Node passed $npass, 0 failed" }
            }
            else { Report FAIL '8.6' 'could not read the Node summary' }
        }
    }
    finally { Pop-Location }
}
else { Report INFO '8.6' 'tests not run (pass -RunTests; serialized, about 30-45 minutes)' }

Write-Host ("Done: {0} FAIL, {1} WARN" -f $script:Fail, $script:Warn) -ForegroundColor $(if ($script:Fail -gt 0) { 'Red' } elseif ($script:Warn -gt 0) { 'Yellow' } else { 'Green' })
exit $(if ($script:Fail -gt 0) { 1 } else { 0 })
