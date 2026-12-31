<#
.SYNOPSIS
  Build a UWP project with VS2015 MSBuild 14 (default) or modern MSBuild (-Modern).

.DESCRIPTION
  Wraps MSBuild with sensible UWP defaults and interprets the result:
  - For UWP projects, CLI builds include packaging. Without a signing certificate MSBuild
    stops with APPX0101; that single error is treated as OK (deploy from VS2015 IDE instead,
    or configure a certificate). Warnings APPX4001 are ignored for pass/fail.
  - Any other error (CSxxxx, XLSxxxx, MSBxxxx, APPX other, MakeAppx : error :) fails the script.
  - VS2015 builds need project.lock.json (restored once by opening the solution in VS2015).
  - Incremental builds can leave a stale PackageLayout and fail in MakeAppx with a
    mapping/entrypoint error; rerun with -Rebuild.
  - ARM must be built with VS2015; modern MSBuild ARM packaging fails on target SDK > 22621.

  Pure helper functions (Resolve-MSBuildPath, New-MsBuildArgumentList, Get-BuildDiagnostics)
  can be loaded without running a build by dot-sourcing this file; tests use them.

.PARAMETER Project
  Path to the .csproj (preferred) or .sln.

.PARAMETER Configuration
  Debug (default) or Release.

.PARAMETER Platform
  x86, x64, ARM or ARM64.

.PARAMETER Rebuild
  Use /t:Rebuild instead of the default Build target.

.PARAMETER Modern
  Use a modern MSBuild installation (VS2022/VS2026) and /restore, for x86/x64 cross-checks.

.PARAMETER MSBuildPath
  Explicit MSBuild.exe path (overrides auto-detection).

.PARAMETER ShowOutput
  Print the full MSBuild output instead of warnings/errors/last lines.

.EXAMPLE
  .\build-vs2015.ps1 -Project .\App\App.csproj -Configuration Debug -Platform ARM
#>
[CmdletBinding()]
param(
    [string]$Project = '',

    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',

    [ValidateSet('x86', 'x64', 'ARM', 'ARM64')]
    [string]$Platform = 'x86',

    [switch]$Rebuild,

    [switch]$Modern,

    [string]$MSBuildPath = '',

    [switch]$ShowOutput
)

$ErrorActionPreference = 'Stop'
$pf86 = [Environment]::GetFolderPath('ProgramFilesX86')
$pf64 = [Environment]::GetFolderPath('ProgramFiles')

function Resolve-MSBuildPath {
    param([bool]$UseModern, [string]$Explicit)

    if ($Explicit) {
        if (Test-Path -LiteralPath $Explicit) { return (Resolve-Path -LiteralPath $Explicit).Path }
        throw "MSBuild not found at explicit path: $Explicit"
    }

    if (-not $UseModern) {
        $p = Join-Path $pf86 'MSBuild\14.0\Bin\MSBuild.exe'
        if (Test-Path -LiteralPath $p) { return $p }
        throw "VS2015 MSBuild 14 not found at $p. Install Visual Studio 2015 Update 3 (or pass -MSBuildPath)."
    }

    $candidates = New-Object System.Collections.Generic.List[string]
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
            $candidates.Add((Join-Path $root $rel))
        }
    }
    foreach ($c in $candidates) {
        if (Test-Path -LiteralPath $c) { return $c }
    }
    $vswhere = Join-Path $pf86 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path -LiteralPath $vswhere) {
        $found = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' 2>$null | Select-Object -First 1
        if ($found -and (Test-Path -LiteralPath $found)) { return $found }
    }
    throw 'Modern MSBuild not found. Pass -MSBuildPath or install VS2022/VS2026.'
}

function New-MsBuildArgumentList {
    param(
        [string]$ProjectPath,
        [string]$Configuration = 'Debug',
        [string]$Platform = 'x86',
        [bool]$Rebuild = $false,
        [bool]$Modern = $false
    )
    $arguments = @(
        $ProjectPath,
        '/nologo',
        '/m',
        '/v:m',
        ('/p:Configuration=' + $Configuration),
        ('/p:Platform=' + $Platform)
    )
    if ($Rebuild) { $arguments += '/t:Rebuild' } else { $arguments += '/t:Build' }
    if ($Modern) { $arguments += '/restore' }
    return ,$arguments
}

function Get-BuildDiagnostics {
    param([string[]]$Lines)
    $lines = @($Lines | Where-Object { $null -ne $_ })
    # Match both MSBuild-style codes (error CS1061 / APPX0101) and tool-style lines (MakeAppx : error : ...).
    $errorLines = @($lines | Where-Object { $_ -match ':\s*error\s+[A-Z]+\d+' -or $_ -match ':\s*error\s*:' -or $_ -match '^\s*error\s+[A-Z]+\d+' -or $_ -match '^\s*error\s*:' })
    $warningLines = @($lines | Where-Object { $_ -match ':\s*warning\s+[A-Z]+\d+' -or $_ -match ':\s*warning\s*:' -or $_ -match '^\s*warning\s+[A-Z]+\d+' -or $_ -match '^\s*warning\s*:' })

    $expectedErrorLines = @($errorLines | Where-Object { $_ -match 'APPX0101' })
    $unexpectedErrorLines = @($errorLines | Where-Object { $_ -notmatch 'APPX0101' })
    $otherWarnings = @($warningLines | Where-Object { $_ -notmatch 'APPX4001' })

    return [pscustomobject]@{
        ErrorLines          = $errorLines
        WarningLines        = $warningLines
        ExpectedErrorLines  = $expectedErrorLines
        UnexpectedErrorLines = $unexpectedErrorLines
        OtherWarnings       = $otherWarnings
    }
}

if ($MyInvocation.InvocationName -ne '.') {
    if (-not $Project) {
        Write-Output 'BUILD FAILED: -Project is required (path to .csproj or .sln).'
        exit 2
    }
    if (-not (Test-Path -LiteralPath $Project)) {
        Write-Output ("BUILD FAILED: project not found: " + $Project)
        exit 2
    }
    $projectPath = (Resolve-Path -LiteralPath $Project).Path

    try {
        $msbuild = Resolve-MSBuildPath -UseModern ([bool]$Modern) -Explicit $MSBuildPath
    }
    catch {
        Write-Output ("BUILD FAILED: " + $_.Exception.Message)
        exit 2
    }

    $msbuildArgs = New-MsBuildArgumentList -ProjectPath $projectPath -Configuration $Configuration -Platform $Platform -Rebuild ([bool]$Rebuild) -Modern ([bool]$Modern)

    $modeLabel = if ($Modern) { 'modern MSBuild' } else { 'VS2015 MSBuild 14' }
    Write-Output ("=== Building {0} | {1} | {2} ({3}) ===" -f $projectPath, $Configuration, $Platform, $modeLabel)
    Write-Output ("MSBuild: " + $msbuild)

    $rawLines = @()
    try {
        $rawLines = & $msbuild @msbuildArgs 2>&1 | ForEach-Object { $_.ToString() }
        $exitCode = $LASTEXITCODE
    }
    catch {
        Write-Output ("BUILD FAILED: could not launch MSBuild: " + $_.Exception.Message)
        exit 2
    }

    $diag = Get-BuildDiagnostics -Lines $rawLines
    $errorLines = @($diag.ErrorLines)
    $warningLines = @($diag.WarningLines)
    $expectedErrorLines = @($diag.ExpectedErrorLines)
    $unexpectedErrorLines = @($diag.UnexpectedErrorLines)
    $otherWarnings = @($diag.OtherWarnings)

    if ($ShowOutput) {
        $rawLines | ForEach-Object { Write-Output $_ }
    }
    else {
        if ($warningLines.Count -gt 0) {
            Write-Output '--- warnings ---'
            $warningLines | Select-Object -Unique | ForEach-Object { Write-Output $_ }
        }
        if ($errorLines.Count -gt 0) {
            Write-Output '--- errors ---'
            $errorLines | Select-Object -Unique | ForEach-Object { Write-Output $_ }
        }
        if ($rawLines.Count -gt 0) {
            Write-Output '--- last output lines ---'
            $rawLines | Select-Object -Last 8 | ForEach-Object { Write-Output $_ }
        }
    }

    Write-Output '--- summary ---'
    Write-Output ("MSBuild exit code: {0}; errors: {1} (APPX0101 expected-signing: {2}, other: {3}); warnings: {4} (APPX4001 ignored: {5})" -f `
        $exitCode, $errorLines.Count, $expectedErrorLines.Count, $unexpectedErrorLines.Count, $warningLines.Count, ($warningLines.Count - $otherWarnings.Count))

    if ($unexpectedErrorLines.Count -gt 0) {
        Write-Output 'RESULT: FAILED (unexpected build errors; see above)'
        exit 1
    }

    if ($exitCode -ne 0 -and $expectedErrorLines.Count -eq 0) {
        Write-Output 'RESULT: FAILED (see errors above)'
        Write-Output '        Hint: if MakeAppx reports a mapping/entrypoint error after an incremental build (especially while the solution is open in VS2015), rerun with -Rebuild.'
        exit 1
    }

    if ($expectedErrorLines.Count -gt 0) {
        Write-Output 'RESULT: OK (compile passed; only APPX0101 signing error from CLI packaging remains)'
        Write-Output '        Deploy from VS2015 IDE (layout registration needs no certificate), or configure PackageCertificateKeyFile.'
        exit 0
    }

    Write-Output 'RESULT: OK (build and package completed)'
    exit 0
}
