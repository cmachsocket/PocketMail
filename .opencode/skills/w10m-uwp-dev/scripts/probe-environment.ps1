<#
.SYNOPSIS
  Probe the Windows 10 Mobile / VS2015 UWP development environment.

.DESCRIPTION
  READ-ONLY checks. Reports PASS / WARN / FAIL / INFO for:
  - OS edition (Home cannot run the W10M emulator)
  - Visual Studio 2015 Update 3, MSBuild 14, WindowsXaml v14.0 targets, UWP project templates
  - Windows 10 SDK 10.0.14393.0 and newer SDKs
  - NuGet cache: UniversalWindowsPlatform 5.1.0, Encoding.CodePages 4.0.0
  - optional modern MSBuild / dotnet / git
  - W10M emulator presence + Hyper-V capability
  - connected phone (PnP) and IpOverUsbSvc / portal ports
  - ContentDialog.CloseButtonText availability in 14393 metadata headers (should be absent)

.EXAMPLE
  .\probe-environment.ps1
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Continue'

$script:results = New-Object System.Collections.Generic.List[object]

function Add-Result {
    param([string]$Status, [string]$Item, [string]$Detail)
    $script:results.Add([pscustomobject]@{ Status = $Status; Item = $Item; Detail = $Detail })
}

function Test-FileInfo {
    param([string]$Label, [string]$FilePath)
    if (Test-Path -LiteralPath $FilePath) {
        $vi = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($FilePath)
        Add-Result 'PASS' $Label ("{0} (file version {1})" -f $FilePath, $vi.FileVersion)
        return $true
    }
    Add-Result 'FAIL' $Label ("missing: " + $FilePath)
    return $false
}

$pf86 = [Environment]::GetFolderPath('ProgramFilesX86')
$pf64 = [Environment]::GetFolderPath('ProgramFiles')

# ---------- OS ----------
try {
    $os = Get-CimInstance Win32_OperatingSystem
    Add-Result 'INFO' 'OS' ("{0} | version {1} | build {2} | {3}" -f $os.Caption, $os.Version, $os.BuildNumber, $os.OSArchitecture)
    $isHome = ($os.Caption -match 'Home|家庭')
    Add-Result 'INFO' 'PowerShell' ("{0} ({1})" -f $PSVersionTable.PSVersion, $PSVersionTable.PSEdition)
}
catch {
    Add-Result 'WARN' 'OS' ("could not query Win32_OperatingSystem: " + $_.Exception.Message)
    $isHome = $false
}

# ---------- VS2015 ----------
$vs14Root = Join-Path $pf86 'Microsoft Visual Studio 14.0'
$devenv = Join-Path $vs14Root 'Common7\IDE\devenv.exe'
$haveDevenv = Test-FileInfo 'VS2015 devenv' $devenv
$msbuild14 = Join-Path $pf86 'MSBuild\14.0\Bin\MSBuild.exe'
$haveMsbuild14 = Test-FileInfo 'MSBuild 14' $msbuild14
$xamlTargets = Join-Path $pf86 'MSBuild\Microsoft\WindowsXaml\v14.0\Microsoft.Windows.UI.Xaml.CSharp.targets'
if (Test-Path -LiteralPath $xamlTargets) { Add-Result 'PASS' 'WindowsXaml v14.0 targets' $xamlTargets }
else { Add-Result 'FAIL' 'WindowsXaml v14.0 targets' ("missing: " + $xamlTargets + " (VS2015 UWP workload not installed?)") }

$uapTemplates = Join-Path $vs14Root 'Common7\IDE\ProjectTemplates\CSharp\Windows Root\Windows UAP'
if (Test-Path -LiteralPath $uapTemplates) { Add-Result 'PASS' 'VS2015 UWP templates' $uapTemplates }
else { Add-Result 'WARN' 'VS2015 UWP templates' ("missing: " + $uapTemplates) }

# ---------- Windows Kits ----------
$kitsInclude = Join-Path $pf86 'Windows Kits\10\Include'
if (Test-Path -LiteralPath $kitsInclude) {
    $sdkVersions = Get-ChildItem -LiteralPath $kitsInclude -Directory -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Name
    Add-Result 'INFO' 'SDK include versions' (($sdkVersions | Sort-Object) -join ', ')
    $sdk14393 = Join-Path $kitsInclude '10.0.14393.0'
    if (Test-Path -LiteralPath $sdk14393) { Add-Result 'PASS' 'SDK 10.0.14393.0' $sdk14393 }
    else { Add-Result 'FAIL' 'SDK 10.0.14393.0' ("missing: " + $sdk14393) }

    $controlsHeader = Join-Path $sdk14393 'winrt\windows.ui.xaml.controls.h'
    if (Test-Path -LiteralPath $controlsHeader) {
        $txt = Get-Content -LiteralPath $controlsHeader -Raw -ErrorAction SilentlyContinue
        $hasClose = $txt -match 'CloseButtonText'
        $hasPrimary = $txt -match 'PrimaryButtonText'
        if ($hasPrimary -and -not $hasClose) {
            Add-Result 'PASS' '14393 ContentDialog metadata' 'PrimaryButtonText/SecondaryButtonText present; CloseButtonText/DefaultButton absent (expected; use Primary/Secondary)'
        }
        elseif ($hasClose) {
            Add-Result 'WARN' '14393 ContentDialog metadata' 'CloseButtonText found in this header (unexpected for 14393; verify SDK)'
        }
        else {
            Add-Result 'INFO' '14393 ContentDialog metadata' 'could not find PrimaryButtonText; header format may differ'
        }
    }
    else {
        Add-Result 'INFO' '14393 winrt headers' ('not found: ' + $controlsHeader)
    }

    # The 14393 SDK folder can legitimately contain only AppAnalysis + GenXBF;
    # VS2015 picks makepri from the root bin or a newer SDK. Informational only.
    $makepriCandidates = @(
        (Join-Path $pf86 'Windows Kits\10\bin\10.0.14393.0\x64\makepri.exe'),
        (Join-Path $pf86 'Windows Kits\10\bin\x64\makepri.exe'),
        (Join-Path $pf86 'Windows Kits\10\bin\10.0.26100.0\x64\makepri.exe'))
    $makepriFound = $makepriCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if ($makepriFound) { Add-Result 'INFO' 'makepri.exe' $makepriFound }
    else { Add-Result 'INFO' 'makepri.exe' 'not found under Windows Kits\10\bin (VS2015 build may still work if its tooling is installed)' }
}
else {
    Add-Result 'FAIL' 'Windows 10 SDK' ("missing: " + $kitsInclude)
}

# ---------- NuGet cache ----------
$nuget = Join-Path $env:USERPROFILE '.nuget\packages'
$pkgUwp = Join-Path $nuget 'microsoft.netcore.universalwindowsplatform\5.1.0'
$pkgCodePages = Join-Path $nuget 'system.text.encoding.codepages\4.0.0'
if (Test-Path -LiteralPath $pkgUwp) { Add-Result 'PASS' 'NuGet UWP 5.1.0' $pkgUwp }
else { Add-Result 'WARN' 'NuGet UWP 5.1.0' ('missing in global cache: ' + $pkgUwp + ' (restore while online)') }
if (Test-Path -LiteralPath $pkgCodePages) { Add-Result 'PASS' 'NuGet CodePages 4.0.0' $pkgCodePages }
else { Add-Result 'WARN' 'NuGet CodePages 4.0.0' ('missing in global cache: ' + $pkgCodePages) }

# ---------- modern tools (optional) ----------
$modernMsbuild = $null
$modernCandidates = New-Object System.Collections.Generic.List[string]
foreach ($root in @($pf64, $pf86)) {
    if (-not $root) { continue }
    foreach ($rel in @(
        'Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe',
        'Microsoft Visual Studio\18\Professional\MSBuild\Current\Bin\MSBuild.exe',
        'Microsoft Visual Studio\18\Enterprise\MSBuild\Current\Bin\MSBuild.exe',
        'Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe',
        'Microsoft Visual Studio\2022\Professional\MSBuild\Current\Bin\MSBuild.exe',
        'Microsoft Visual Studio\2022\Enterprise\MSBuild\Current\Bin\MSBuild.exe',
        'Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe')) {
        $modernCandidates.Add((Join-Path $root $rel))
    }
}
$vswhere = Join-Path $pf86 'Microsoft Visual Studio\Installer\vswhere.exe'
if (Test-Path -LiteralPath $vswhere) {
    try {
        $found = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' 2>$null | Select-Object -First 1
        if ($found) { $modernCandidates.Add($found) }
    }
    catch { }
}
foreach ($candidate in $modernCandidates) {
    if (Test-Path -LiteralPath $candidate) { $modernMsbuild = $candidate; break }
}
if ($modernMsbuild) {
    $vi = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($modernMsbuild)
    Add-Result 'INFO' 'Modern MSBuild (optional)' ("{0} ({1})" -f $modernMsbuild, $vi.FileVersion)
}
else { Add-Result 'INFO' 'Modern MSBuild (optional)' 'not found' }

$dotnetCmd = Get-Command dotnet -ErrorAction SilentlyContinue
if ($dotnetCmd) {
    $dnVer = (& dotnet --version 2>$null | Select-Object -First 1)
    Add-Result 'INFO' 'dotnet (optional)' ("{0} | {1}" -f $dotnetCmd.Source, $dnVer)
}
else { Add-Result 'INFO' 'dotnet (optional)' 'not found' }

$gitCmd = Get-Command git -ErrorAction SilentlyContinue
if ($gitCmd) { Add-Result 'INFO' 'git' $gitCmd.Source }

# ---------- emulator / Hyper-V ----------
$emuDir = Join-Path $pf86 'Microsoft SDKs\Windows Kits\10\Emulation'
$emuInstalled = Test-Path -LiteralPath $emuDir
if ($emuInstalled) { Add-Result 'INFO' 'W10M emulator folder' $emuDir }
else { Add-Result 'INFO' 'W10M emulator folder' ('not installed: ' + $emuDir) }

$hyperVStates = @{}
try {
    $features = Get-CimInstance -ClassName Win32_OptionalFeature -Filter "Name='Microsoft-Hyper-V-All' OR Name='VirtualMachinePlatform' OR Name='HypervisorPlatform' OR Name='Microsoft-Hyper-V-Hypervisor'" -ErrorAction Stop
    foreach ($f in $features) { $hyperVStates[$f.Name] = $f.InstallState }
}
catch {
    Add-Result 'WARN' 'Hyper-V features' ('could not query Win32_OptionalFeature: ' + $_.Exception.Message)
}
$vmms = Get-Service -Name vmms -ErrorAction SilentlyContinue
$vmmsRunning = ($vmms -and $vmms.Status -eq 'Running')
$hyperVPlatform = ($hyperVStates['Microsoft-Hyper-V-All'] -eq 1) -or ($hyperVStates['Microsoft-Hyper-V-Hypervisor'] -eq 1)
if ($hyperVStates.Count -gt 0) {
    $detail = ($hyperVStates.GetEnumerator() | Sort-Object Name | ForEach-Object { "{0}={1}" -f $_.Name, $_.Value }) -join '; '
    Add-Result 'INFO' 'Hyper-V optional features' ($detail + "; vmms service=" + $(if ($vmms) { $vmms.Status } else { 'absent' }))
}
if ($emuInstalled -and ($hyperVPlatform -or $vmmsRunning)) {
    Add-Result 'INFO' 'W10M emulator feasibility' 'emulator folder and a Hyper-V service are present; still verify Hyper-V Platform fully works before relying on the emulator.'
}
elseif ($emuInstalled) {
    Add-Result 'WARN' 'W10M emulator feasibility' 'emulator files exist but Hyper-V Platform / vmms is not clearly available; emulator may fail. Keep local x86 + real Lumia as the primary path.'
}
elseif ($isHome -and -not ($hyperVPlatform -or $vmmsRunning)) {
    Add-Result 'WARN' 'W10M emulator feasibility' 'W10M emulator not installed and Windows Home lacks the full Hyper-V Platform: do not plan on the emulator. Use local x86 target + real Lumia.'
}
else {
    Add-Result 'WARN' 'W10M emulator feasibility' 'W10M emulator images are not installed. Default plan: local x86 target + real Lumia; install emulator only if the user explicitly needs it and Hyper-V works.'
}

# ---------- phone / USB ----------
$phones = @()
try {
    $phones = Get-CimInstance Win32_PnPEntity -ErrorAction Stop | Where-Object {
        ($_.PNPDeviceID -match 'VID_045E&PID_0A00') -or ($_.Name -match 'Lumia|Windows Phone')
    }
}
catch { }
if ($phones -and $phones.Count -gt 0) {
    $names = ($phones | ForEach-Object { $_.Name } | Select-Object -Unique) -join ' | '
    Add-Result 'PASS' 'Phone (PnP)' $names
}
else {
    Add-Result 'WARN' 'Phone (PnP)' 'no Lumia / Windows Phone PnP device detected (USB connected only?)'
}

$ipSvc = Get-Service -Name IpOverUsbSvc -ErrorAction SilentlyContinue
if ($ipSvc) { Add-Result 'INFO' 'IpOverUsbSvc' $ipSvc.Status }
else { Add-Result 'INFO' 'IpOverUsbSvc' 'service not found' }

try {
    $ports = Get-NetTCPConnection -State Listen -ErrorAction Stop | Where-Object { $_.LocalPort -in @(10080, 10443) } | Select-Object -ExpandProperty LocalPort -Unique
    if ($ports) { Add-Result 'INFO' 'USB portal listeners' (($ports | Sort-Object) -join ', ') }
    else { Add-Result 'INFO' 'USB portal listeners' 'none of 10080/10443 listening' }
}
catch { }

# ---------- print ----------
Write-Output '================ W10M / VS2015 UWP environment probe ================'
foreach ($group in @('INFO', 'PASS', 'WARN', 'FAIL')) {
    $items = $script:results | Where-Object { $_.Status -eq $group }
    foreach ($r in $items) {
        Write-Output ("[{0}] {1}: {2}" -f $r.Status.PadRight(4), $r.Item, $r.Detail)
    }
}
$failCount = @($script:results | Where-Object { $_.Status -eq 'FAIL' }).Count
$warnCount = @($script:results | Where-Object { $_.Status -eq 'WARN' }).Count
Write-Output '-----------------------------------------------------------------------'
Write-Output ("Summary: {0} FAIL, {1} WARN. FAIL on devenv/MSBuild14/SDK14393 means the VS2015 target cannot be met." -f $failCount, $warnCount)
exit 0
