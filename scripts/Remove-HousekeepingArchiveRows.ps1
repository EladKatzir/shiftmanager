<#
.SYNOPSIS
    Removes the rows that contain given text (for example one person's e-mail or user id) from the housekeeping archive zips,
    keeping every zip valid for the application.

.DESCRIPTION
    The nightly housekeeping job (Housekeeping:Mode = Apply) moves old audit-log, API-log and note-revision rows out of the database into
    <ArchiveDirectory>\<Table>\<yyyy-MM>[-N].zip. Each zip holds rows.jsonl (one JSON row per line) and manifest.json (row count, lowest and
    highest id, SHA-256 of rows.jsonl). The application reads a zip only if the manifest matches the rows; a zip edited by hand without
    rebuilding the manifest is set aside as *.bad-* (and still holds the data). This script takes every line that contains one of the -Match
    texts out of the rows file and rebuilds the manifest, so the zip stays valid.

    Without -Apply it only reports what it would do. With -Apply it rewrites each zip that has a matching row (a zip left with no row is
    deleted). The rewritten zip is written next to the original under a scratch name, read back and checked, and only then replaces it.
    Files named *.zip.bad-* are processed too.

    Run it with the application pool STOPPED (or well away from the nightly run time, default 03:30), on the server, as the account that
    owns the archive folder. It does not touch the database: the person's rows there are removed by the application's own erasure path.
    A matching row is found by text: the rows are JSON with every column, Hebrew and other characters stored as they are, double quotes and
    backslashes escaped. Search for an e-mail address or a number that cannot occur elsewhere (a user id such as '"UserId":42,' with the
    quotes and the comma), and read the per-zip counts of the report run before using -Apply.

    The old file's disk blocks are released, not overwritten: use the site's own secure-erase procedure if it requires one.

.PARAMETER ArchiveRoot
    The housekeeping archive folder (Housekeeping:ArchiveDirectory; default <application folder>\Archives\housekeeping).

.PARAMETER Match
    One or more texts; a row is removed when its line contains any of them (case-insensitive).

.PARAMETER Apply
    Really rewrite or delete. Without it nothing is changed.

.EXAMPLE
    .\scripts\Remove-HousekeepingArchiveRows.ps1 -ArchiveRoot D:\ShiftManager\Archives\housekeeping -Match 'name@example.com'
    .\scripts\Remove-HousekeepingArchiveRows.ps1 -ArchiveRoot D:\ShiftManager\Archives\housekeeping -Match 'name@example.com' -Apply

.NOTES
    ASCII-only output. Windows PowerShell 5.1 or later.
#>

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string] $ArchiveRoot,
    [Parameter(Mandatory = $true)] [string[]] $Match,
    [switch] $Apply
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$utf8 = New-Object System.Text.UTF8Encoding($false)

if (-not (Test-Path -LiteralPath $ArchiveRoot -PathType Container)) {
    throw "The archive folder '$ArchiveRoot' does not exist."
}

function Get-EntryText {
    param($Zip, [string] $Name)
    $entry = $Zip.GetEntry($Name)
    $reader = New-Object System.IO.StreamReader($entry.Open(), $utf8)
    try { return $reader.ReadToEnd() } finally { $reader.Dispose() }
}

# The rows of an archive zip and its manifest, or $null when the file is not one (two entries: rows.jsonl and manifest.json).
function Read-Archive {
    param([string] $Path)
    try {
        $zip = [System.IO.Compression.ZipFile]::OpenRead($Path)
    } catch {
        return $null
    }
    try {
        if ($zip.Entries.Count -ne 2 -or $null -eq $zip.GetEntry('rows.jsonl') -or $null -eq $zip.GetEntry('manifest.json')) { return $null }
        # (an explicit char[]: Windows PowerShell 5.1 has no Split(char, options) and would read the options as a second separator)
        $rows = (Get-EntryText $zip 'rows.jsonl').Split([char[]] @([char]10), [System.StringSplitOptions]::RemoveEmptyEntries)
        $manifest = (Get-EntryText $zip 'manifest.json') | ConvertFrom-Json
        return [pscustomobject]@{ Rows = [string[]] $rows; Manifest = $manifest }
    } finally {
        $zip.Dispose()
    }
}

function Test-RowMatches {
    param([string] $Line)
    foreach ($text in $Match) {
        if ($text.Length -gt 0 -and $Line.IndexOf($text, [System.StringComparison]::OrdinalIgnoreCase) -ge 0) { return $true }
    }
    return $false
}

# The lowest id, the highest id and the SHA-256 the application's manifest check expects: the hash of every line followed by LF.
function Get-RowsFacts {
    param([string[]] $Lines)
    $min = [long]::MaxValue
    $max = [long]::MinValue
    foreach ($line in $Lines) {
        $found = [regex]::Match($line, '^\{"Id":(-?\d+)')
        if (-not $found.Success) { throw "A row does not start with its id: '$($line.Substring(0, [Math]::Min(40, $line.Length)))'" }
        $id = [long] $found.Groups[1].Value
        if ($id -lt $min) { $min = $id }
        if ($id -gt $max) { $max = $id }
    }
    $bytes = $utf8.GetBytes((($Lines -join "`n") + "`n"))
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { $hex = ([System.BitConverter]::ToString($sha.ComputeHash($bytes)) -replace '-', '').ToLowerInvariant() } finally { $sha.Dispose() }
    return [pscustomobject]@{ MinId = $min; MaxId = $max; Sha256 = $hex; Bytes = $bytes }
}

function Write-Archive {
    param([string] $TargetPath, [string[]] $Lines, $Manifest)
    $facts = Get-RowsFacts $Lines
    $Manifest.rowCount = $Lines.Count
    $Manifest.minId = $facts.MinId
    $Manifest.maxId = $facts.MaxId
    $Manifest.sha256 = $facts.Sha256

    $zip = [System.IO.Compression.ZipFile]::Open($TargetPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        $rowsEntry = $zip.CreateEntry('rows.jsonl', [System.IO.Compression.CompressionLevel]::Optimal)
        $stream = $rowsEntry.Open()
        try { $stream.Write($facts.Bytes, 0, $facts.Bytes.Length) } finally { $stream.Dispose() }

        $manifestEntry = $zip.CreateEntry('manifest.json', [System.IO.Compression.CompressionLevel]::Optimal)
        $writer = New-Object System.IO.StreamWriter($manifestEntry.Open(), $utf8)
        try { $writer.Write(($Manifest | ConvertTo-Json -Depth 4)) } finally { $writer.Dispose() }
    } finally {
        $zip.Dispose()
    }
    return $facts
}

$files = @(Get-ChildItem -LiteralPath $ArchiveRoot -Recurse -File | Where-Object { $_.Name -match '\.zip($|\.bad-)' } | Sort-Object FullName)
Write-Output ("Archive folder: {0} ({1} zip file(s))" -f $ArchiveRoot, $files.Count)

$matchedRows = 0
$touched = 0
foreach ($file in $files) {
    $relative = $file.FullName.Substring($ArchiveRoot.TrimEnd('\').Length).TrimStart('\')
    $archive = Read-Archive $file.FullName
    if ($null -eq $archive) {
        Write-Output ("SKIPPED (not an archive zip, or unreadable): {0}" -f $relative)
        continue
    }

    $keep = @($archive.Rows | Where-Object { -not (Test-RowMatches $_) })
    $hits = $archive.Rows.Count - $keep.Count
    if ($hits -eq 0) { continue }
    $matchedRows += $hits
    $touched++

    if (-not $Apply) {
        Write-Output ("{0}: {1} of {2} row(s) match (not changed; run again with -Apply)" -f $relative, $hits, $archive.Rows.Count)
        continue
    }

    if ($keep.Count -eq 0) {
        Remove-Item -LiteralPath $file.FullName -Force
        Write-Output ("{0}: all {1} row(s) matched; the zip was deleted" -f $relative, $hits)
        continue
    }

    $scratch = Join-Path $file.DirectoryName ($file.Name + '.erasing-' + [guid]::NewGuid().ToString('N') + '.tmp')
    try {
        [void] (Write-Archive $scratch $keep $archive.Manifest)
        $check = Read-Archive $scratch
        $facts = Get-RowsFacts $keep
        if ($null -eq $check -or $check.Rows.Count -ne $keep.Count -or $check.Manifest.sha256 -ne $facts.Sha256 -or $check.Manifest.rowCount -ne $keep.Count) {
            throw "The rewritten zip for '$relative' did not read back correctly; the original was not changed."
        }
        Move-Item -LiteralPath $scratch -Destination $file.FullName -Force
    } finally {
        if (Test-Path -LiteralPath $scratch) { Remove-Item -LiteralPath $scratch -Force }
    }
    Write-Output ("{0}: {1} of {2} row(s) removed; {3} left" -f $relative, $hits, $archive.Rows.Count, $keep.Count)
}

if ($Apply) {
    Write-Output ("Done: {0} row(s) removed from {1} zip(s)." -f $matchedRows, $touched)
} else {
    Write-Output ("Report only: {0} row(s) in {1} zip(s) match. Nothing was changed; run again with -Apply." -f $matchedRows, $touched)
}
