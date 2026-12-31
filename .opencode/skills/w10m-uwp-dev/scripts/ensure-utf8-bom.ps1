<#
.SYNOPSIS
  Ensure text source files are UTF-8 with BOM (required on Chinese Windows / VS2015).

.DESCRIPTION
  Scans the given paths recursively and adds a UTF-8 BOM (EF BB BF) to supported files
  that lack one, or only reports them with -Check. Skips build output and VCS folders.
  UTF-16 files are reported and left untouched.

.EXAMPLE
  .\ensure-utf8-bom.ps1 -Path C:\src\App

.EXAMPLE
  .\ensure-utf8-bom.ps1 -Path . -Check
  # exits 1 when any supported file is missing the BOM
#>
[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [string[]]$Path = @('.'),

    [switch]$Check,

    [switch]$Quiet
)

$ErrorActionPreference = 'Stop'

$extensions = @(
    '.cs', '.xaml', '.csproj', '.props', '.targets', '.xml', '.appxmanifest',
    '.json', '.resw', '.sln', '.ps1', '.psd1', '.psm1', '.txt', '.template'
)

$excludeDirs = @('bin', 'obj', 'AppPackages', '.git', '.vs', 'packages', 'node_modules', 'BundleArtifacts', 'TestResults')

function Test-ExcludedPath {
    param([string]$FullPath)
    $parts = $FullPath -split '[\\/]'
    foreach ($part in $parts) {
        if ($excludeDirs -contains $part) { return $true }
    }
    return $false
}

$targets = New-Object System.Collections.Generic.List[string]
foreach ($p in $Path) {
    if (-not (Test-Path -LiteralPath $p)) {
        Write-Warning "Path not found: $p"
        continue
    }
    $item = Get-Item -LiteralPath $p
    if ($item.PSIsContainer) {
        $files = Get-ChildItem -LiteralPath $item.FullName -Recurse -File -ErrorAction SilentlyContinue
        foreach ($f in $files) {
            if (Test-ExcludedPath $f.FullName) { continue }
            if ($extensions -contains $f.Extension.ToLowerInvariant()) { $targets.Add($f.FullName) }
        }
    }
    elseif ($extensions -contains $item.Extension.ToLowerInvariant()) {
        $targets.Add($item.FullName)
    }
}

$already = 0
$fixed = 0
$missing = 0
$skippedNonUtf8 = 0

foreach ($file in ($targets | Sort-Object -Unique)) {
    $bytes = [System.IO.File]::ReadAllBytes($file)
    $hasBom = ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF)
    if ($hasBom) { $already++; continue }

    if ($bytes.Length -ge 2 -and (($bytes[0] -eq 0xFF -and $bytes[1] -eq 0xFE) -or ($bytes[0] -eq 0xFE -and $bytes[1] -eq 0xFF))) {
        $skippedNonUtf8++
        if (-not $Quiet) { Write-Warning "Skipped UTF-16 file: $file" }
        continue
    }

    if ($Check) {
        $missing++
        if (-not $Quiet) { Write-Output ("MISSING BOM: " + $file) }
    }
    else {
        $newBytes = New-Object byte[] ($bytes.Length + 3)
        $newBytes[0] = 0xEF; $newBytes[1] = 0xBB; $newBytes[2] = 0xBF
        if ($bytes.Length -gt 0) { [Array]::Copy($bytes, 0, $newBytes, 3, $bytes.Length) }
        [System.IO.File]::WriteAllBytes($file, $newBytes)
        $fixed++
        if (-not $Quiet) { Write-Output ("BOM added: " + $file) }
    }
}

$summary = "Scanned: $($targets.Count) | already BOM: $already | missing/added: $(if ($Check) { $missing } else { $fixed }) | skipped non-UTF8: $skippedNonUtf8"
if (-not $Quiet) { Write-Output $summary }
if ($Check -and $missing -gt 0) { exit 1 }
exit 0
