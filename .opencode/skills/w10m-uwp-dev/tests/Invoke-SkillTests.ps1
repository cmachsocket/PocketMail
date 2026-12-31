<#
.SYNOPSIS
  Self-contained unit tests for the w10m-uwp-dev skill (scripts, templates, SKILL.md integrity).

.DESCRIPTION
  Uses only Windows PowerShell 5.1 built-ins: no Pester, no network, no phone, no VS2015, no build.
  Tests that need a child process (scripts calling exit) launch powershell.exe -File.
  Environment-dependent checks adapt to the host (VS2015 present or absent).

  Exit code: 0 when all selected tests pass, 1 otherwise.

.PARAMETER Filter
  Only run tests whose function name matches this regex (e.g. -Filter ensure-utf8-bom).

.PARAMETER Quiet
  Suppress the individual PASS lines (failures and the summary are still printed).

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\Invoke-SkillTests.ps1

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\Invoke-SkillTests.ps1 -Filter portal
#>
[CmdletBinding()]
param(
    [string]$Filter = '',
    [switch]$Quiet
)

$ErrorActionPreference = 'Stop'
$SkillRoot = Split-Path -Parent $PSScriptRoot
$ScriptsDir = Join-Path $SkillRoot 'scripts'
$TemplatesDir = Join-Path $SkillRoot 'templates'

$psCmd = Get-Command powershell.exe -ErrorAction SilentlyContinue | Select-Object -First 1
if ($psCmd) { $script:WinPs = $psCmd.Source } else { $script:WinPs = Join-Path $PSHOME 'powershell.exe' }

$script:TempRoot = Join-Path $env:TEMP ('w10m-skill-tests-' + [guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $script:TempRoot -Force)
$script:DirCounter = 0

# ---------------------------------------------------------------------------
# Assertions and helpers
# ---------------------------------------------------------------------------
function Assert-True {
    param([bool]$Condition, [string]$Message)
    if (-not $Condition) { throw ('Assertion failed: ' + $Message) }
}

function Assert-False {
    param([bool]$Condition, [string]$Message)
    if ($Condition) { throw ('Assertion failed: ' + $Message) }
}

function Assert-Equal {
    param($Expected, $Actual, [string]$Message)
    if ($Expected -ne $Actual) {
        throw ("Assertion failed: {0}`n    expected: [{1}]`n    actual:   [{2}]" -f $Message, $Expected, $Actual)
    }
}

function Assert-Match {
    param([string]$Text, [string]$Pattern, [string]$Message)
    if ($Text -notmatch $Pattern) {
        $oneLine = ($Text -replace "`r?`n", ' | ')
        if ($oneLine.Length -gt 600) { $oneLine = $oneLine.Substring(0, 600) + '...' }
        throw ("Assertion failed: {0}`n    pattern: {1}`n    text:    {2}" -f $Message, $Pattern, $oneLine)
    }
}

function Assert-Contains {
    param($Collection, $Item, [string]$Message)
    $found = $false
    foreach ($x in @($Collection)) { if ($x -eq $Item) { $found = $true; break } }
    if (-not $found) {
        throw ("Assertion failed: {0}`n    item not found: [{1}]`n    in: [{2}]" -f $Message, $Item, (@($Collection) -join ', '))
    }
}

function Skip-Test {
    param([string]$Reason)
    throw ('SKIP: ' + $Reason)
}

function New-TestDir {
    $script:DirCounter++
    $p = Join-Path $script:TempRoot ('t' + $script:DirCounter)
    [void](New-Item -ItemType Directory -Path $p -Force)
    return $p
}

function Write-TestTextFile {
    param([string]$Path, [string]$Text, [bool]$Bom = $false)
    $dir = Split-Path -Parent $Path
    if ($dir -and -not (Test-Path -LiteralPath $dir)) { [void](New-Item -ItemType Directory -Path $dir -Force) }
    $enc = New-Object System.Text.UTF8Encoding($Bom)
    [IO.File]::WriteAllText($Path, $Text, $enc)
}

function Test-FileHasBom {
    param([string]$Path)
    $b = [IO.File]::ReadAllBytes($Path)
    return ($b.Length -ge 3 -and $b[0] -eq 0xEF -and $b[1] -eq 0xBB -and $b[2] -eq 0xBF)
}

function Invoke-ChildPowerShell {
    param([string]$ScriptPath, [string[]]$Arguments = @())
    $out = & $script:WinPs -NoProfile -ExecutionPolicy Bypass -File $ScriptPath @Arguments 2>&1 | ForEach-Object { $_.ToString() }
    $code = $LASTEXITCODE
    return [pscustomobject]@{ ExitCode = $code; Output = ($out -join "`n") }
}

function Invoke-SkillScript {
    param([string]$Name, [string[]]$Arguments = @())
    return Invoke-ChildPowerShell -ScriptPath (Join-Path $ScriptsDir $Name) -Arguments $Arguments
}

# ---------------------------------------------------------------------------
# ensure-utf8-bom.ps1
# ---------------------------------------------------------------------------
function Test-EnsureUtf8BomAdds {
    $dir = New-TestDir
    $cs = Join-Path $dir 'a.cs'; Write-TestTextFile $cs 'class A {}' $false
    $ps = Join-Path $dir 'b.ps1'; Write-TestTextFile $ps 'Write-Output 1' $false
    $json = Join-Path $dir 'project.json'; Write-TestTextFile $json '{"a":1}' $false
    $md = Join-Path $dir 'notes.md'; Write-TestTextFile $md '# notes' $false
    $already = Join-Path $dir 'already.cs'; Write-TestTextFile $already 'class B {}' $true
    $alreadyHash = (Get-FileHash -LiteralPath $already -Algorithm SHA256).Hash
    $binCs = Join-Path $dir 'bin\x.cs'; Write-TestTextFile $binCs 'class X {}' $false
    $objCs = Join-Path $dir 'obj\y.cs'; Write-TestTextFile $objCs 'class Y {}' $false
    $sub = Join-Path $dir 'sub\e.csproj'; Write-TestTextFile $sub '<Project />' $false

    $r = Invoke-SkillScript 'ensure-utf8-bom.ps1' @('-Path', $dir)
    Assert-Equal 0 $r.ExitCode 'ensure-utf8-bom should exit 0'
    Assert-True (Test-FileHasBom $cs) 'a.cs should get a BOM'
    Assert-True (Test-FileHasBom $ps) 'b.ps1 should get a BOM'
    Assert-True (Test-FileHasBom $json) 'project.json should get a BOM'
    Assert-True (Test-FileHasBom $sub) 'sub\e.csproj should get a BOM'
    Assert-False (Test-FileHasBom $md) 'notes.md must be ignored (markdown keeps no BOM)'
    Assert-False (Test-FileHasBom $binCs) 'bin\x.cs must be excluded'
    Assert-False (Test-FileHasBom $objCs) 'obj\y.cs must be excluded'
    Assert-Equal $alreadyHash (Get-FileHash -LiteralPath $already -Algorithm SHA256).Hash 'already-BOM file must stay byte-identical'
    Assert-Match $r.Output 'Scanned: 5 \| already BOM: 1 \| missing/added: 4 \| skipped non-UTF8: 0' 'summary counts'

    $r2 = Invoke-SkillScript 'ensure-utf8-bom.ps1' @('-Path', $dir, '-Check')
    Assert-Equal 0 $r2.ExitCode '-Check should exit 0 after fixing'
    Assert-Match $r2.Output 'missing/added: 0' '-Check summary after fixing'
}

function Test-EnsureUtf8BomCheckMode {
    $dir = New-TestDir
    $f = Join-Path $dir 'm.cs'; Write-TestTextFile $f 'class M {}' $false
    $before = [IO.File]::ReadAllBytes($f)

    $r = Invoke-SkillScript 'ensure-utf8-bom.ps1' @('-Path', $dir, '-Check')
    Assert-Equal 1 $r.ExitCode '-Check must exit 1 when a BOM is missing'
    Assert-Match $r.Output 'MISSING BOM:'
    Assert-Match $r.Output 'missing/added: 1'
    Assert-False (Test-FileHasBom $f) '-Check must not modify the file'
    Assert-Equal $before.Length ([IO.File]::ReadAllBytes($f)).Length 'file length unchanged'
}

function Test-EnsureUtf8BomQuiet {
    $dir = New-TestDir
    $f = Join-Path $dir 'q.cs'; Write-TestTextFile $f 'class Q {}' $false

    $r = Invoke-SkillScript 'ensure-utf8-bom.ps1' @('-Path', $dir, '-Quiet')
    Assert-Equal 0 $r.ExitCode
    Assert-Equal '' $r.Output.Trim() '-Quiet should print nothing'
    Assert-True (Test-FileHasBom $f) 'q.cs should get a BOM in quiet mode'
}

function Test-EnsureUtf8BomSkipsUtf16 {
    $dir = New-TestDir
    $u = Join-Path $dir 'u.cs'
    $text = 'class U {}'
    $payload = [Text.Encoding]::Unicode.GetBytes($text)
    $bytes = New-Object byte[] (2 + $payload.Length)
    $bytes[0] = 0xFF; $bytes[1] = 0xFE
    [Array]::Copy($payload, 0, $bytes, 2, $payload.Length)
    [IO.File]::WriteAllBytes($u, $bytes)
    $hashBefore = (Get-FileHash -LiteralPath $u -Algorithm SHA256).Hash
    $c = Join-Path $dir 'c.cs'; Write-TestTextFile $c 'class C {}' $false

    $r = Invoke-SkillScript 'ensure-utf8-bom.ps1' @('-Path', $dir)
    Assert-Equal 0 $r.ExitCode
    Assert-Match $r.Output 'skipped non-UTF8: 1'
    Assert-Equal $hashBefore (Get-FileHash -LiteralPath $u -Algorithm SHA256).Hash 'UTF-16 file must stay byte-identical'
    Assert-True (Test-FileHasBom $c) 'sibling UTF-8 file should still get a BOM'
}

# ---------------------------------------------------------------------------
# probe-environment.ps1
# ---------------------------------------------------------------------------
function Test-ProbeEnvironmentReport {
    $r = Invoke-SkillScript 'probe-environment.ps1' @()
    Assert-Equal 0 $r.ExitCode 'probe-environment must always exit 0'
    Assert-Match $r.Output 'W10M / VS2015 UWP environment probe'
    Assert-Match $r.Output 'Summary: \d+ FAIL, \d+ WARN'
    Assert-Match $r.Output 'VS2015 devenv'
    Assert-Match $r.Output 'MSBuild 14'
    Assert-Match $r.Output 'Phone \(PnP\)'
    $devenv = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio 14.0\Common7\IDE\devenv.exe'
    if (Test-Path -LiteralPath $devenv) {
        Assert-Match $r.Output '\[PASS\] VS2015 devenv' 'VS2015 is installed on this host, expected PASS'
    }
    # The 14393 SDK header is only present on hosts that have the VS2015 UWP workload;
    # the probe skips the ContentDialog metadata line elsewhere (e.g. GitHub-hosted runners).
    $header14393 = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\Include\10.0.14393.0\winrt\windows.ui.xaml.controls.h'
    if (Test-Path -LiteralPath $header14393) {
        Assert-Match $r.Output 'SDK 10\.0\.14393\.0'
        Assert-Match $r.Output 'ContentDialog metadata'
    }
}

# ---------------------------------------------------------------------------
# build-vs2015.ps1
# ---------------------------------------------------------------------------
function Test-BuildScriptArgumentErrors {
    $dir = New-TestDir
    $r = Invoke-SkillScript 'build-vs2015.ps1' @()
    Assert-Equal 2 $r.ExitCode 'missing -Project should exit 2'
    Assert-Match $r.Output 'BUILD FAILED: -Project is required'

    $missing = Join-Path $dir 'NoSuch.csproj'
    $r = Invoke-SkillScript 'build-vs2015.ps1' @('-Project', $missing)
    Assert-Equal 2 $r.ExitCode 'nonexistent project should exit 2'
    Assert-Match $r.Output 'BUILD FAILED: project not found'

    $dummy = Join-Path $dir 'Dummy.csproj'; Write-TestTextFile $dummy '<Project />' $false
    $badMsb = Join-Path $dir 'NoSuchMSBuild.exe'
    $r = Invoke-SkillScript 'build-vs2015.ps1' @('-Project', $dummy, '-MSBuildPath', $badMsb)
    Assert-Equal 2 $r.ExitCode 'bad explicit -MSBuildPath should exit 2'
    Assert-Match $r.Output 'MSBuild not found at explicit path'
}

function Test-BuildArgumentList {
    . (Join-Path $ScriptsDir 'build-vs2015.ps1')

    $a = New-MsBuildArgumentList -ProjectPath 'C:\p\App.csproj' -Configuration 'Debug' -Platform 'x86' -Rebuild $false -Modern $false
    $a = @($a)
    Assert-Contains $a 'C:\p\App.csproj' 'project path is passed'
    Assert-Contains $a '/p:Configuration=Debug' 'configuration property'
    Assert-Contains $a '/p:Platform=x86' 'platform property'
    Assert-Contains $a '/t:Build' 'default target is Build'
    Assert-False ($a -contains '/t:Rebuild') 'no Rebuild by default'
    Assert-False ($a -contains '/restore') 'no restore by default'

    $b = New-MsBuildArgumentList -ProjectPath 'C:\p\App.csproj' -Configuration 'Release' -Platform 'ARM' -Rebuild $true -Modern $true
    $b = @($b)
    Assert-Contains $b '/t:Rebuild' 'Rebuild target when -Rebuild'
    Assert-Contains $b '/restore' 'restore for modern MSBuild'
    Assert-Contains $b '/p:Configuration=Release' 'Release configuration'
    Assert-Contains $b '/p:Platform=ARM' 'ARM platform'
}

function Test-BuildDiagnosticsParsing {
    . (Join-Path $ScriptsDir 'build-vs2015.ps1')
    $lines = @(
        'C:\src\App.cs(10,5): error CS1061: ContentDialog does not contain a definition for CloseButtonText',
        'MakeAppx : error : Package creation failed.',
        'C:\src\App.cs(1,1): warning CS0168: The variable is declared but never used',
        'warning APPX4001: AppxBundlePlatforms not explicitly set',
        'C:\src\AppxManifest.xml : error APPX0101: The package is not signed.'
    )
    $d = Get-BuildDiagnostics -Lines $lines
    Assert-Equal 3 @($d.ErrorLines).Count 'error lines'
    Assert-Equal 2 @($d.WarningLines).Count 'warning lines'
    Assert-Equal 1 @($d.ExpectedErrorLines).Count 'APPX0101 is the only expected error'
    Assert-Equal 2 @($d.UnexpectedErrorLines).Count 'compiler + MakeAppx errors are unexpected'
    Assert-Equal 1 @($d.OtherWarnings).Count 'APPX4001 warnings are ignored'
    Assert-Match (@($d.UnexpectedErrorLines) -join "`n") 'MakeAppx'
    Assert-Match (@($d.UnexpectedErrorLines) -join "`n") 'CS1061'
    Assert-Match (@($d.ExpectedErrorLines) -join "`n") 'APPX0101'

    $empty = Get-BuildDiagnostics -Lines @('plain text', '', $null)
    Assert-Equal 0 @($empty.ErrorLines).Count 'plain text has no errors'
    Assert-Equal 0 @($empty.WarningLines).Count 'plain text has no warnings'
}

# ---------------------------------------------------------------------------
# device-portal.ps1
# ---------------------------------------------------------------------------
function Test-PortalCookieParsing {
    . (Join-Path $ScriptsDir 'device-portal.ps1')
    $dir = New-TestDir
    $jar = Join-Path $dir 'cookies.txt'
    $lines = @(
        '# Netscape HTTP Cookie File',
        ("#HttpOnly_192.168.1.50`tFALSE`t/`tTRUE`t0`tWMID`tabc+123/=="),
        ("192.168.1.50`tFALSE`t/`tFALSE`t0`tCSRF-Token`ttok-xyz"),
        'bad line without tabs',
        ("#HttpOnly_192.168.1.50`tFALSE`t/`tFALSE`t0`tSpacey`tname with spaces")
    )
    [IO.File]::WriteAllLines($jar, $lines)

    $cookies = @(Read-PortalCookieJar -JarPath $jar)
    Assert-Equal 3 $cookies.Count 'comment, malformed and prefix lines handled'
    Assert-Equal 'WMID' $cookies[0].Name 'first cookie name'
    Assert-Equal 'abc+123/==' $cookies[0].Value 'HttpOnly cookie value'
    Assert-True $cookies[0].HttpOnly 'HttpOnly flag is parsed'
    Assert-True $cookies[0].Secure 'Secure flag is parsed'
    Assert-Equal 'CSRF-Token' $cookies[1].Name 'second cookie name'
    Assert-Equal 'tok-xyz' $cookies[1].Value 'second cookie value'
    Assert-False $cookies[1].HttpOnly 'non-HttpOnly cookie flag'
    Assert-Equal 'name with spaces' $cookies[2].Value 'values with spaces survive'

    Assert-Equal 'abc+123/==' (Get-CookieValue -JarPath $jar -Name 'WMID') 'Get-CookieValue WMID'
    Assert-Equal 'tok-xyz' (Get-CookieValue -JarPath $jar -Name 'CSRF-Token') 'Get-CookieValue CSRF-Token'
    Assert-Equal $null (Get-CookieValue -JarPath $jar -Name 'Missing') 'unknown cookie is null'

    $missingJar = Join-Path $dir 'nope.txt'
    Assert-Equal 0 @(Read-PortalCookieJar -JarPath $missingJar).Count 'missing jar yields no cookies'
    Assert-Equal $null (Get-CookieValue -JarPath $missingJar -Name 'WMID') 'missing jar cookie is null'
}

function Test-PortalBase64Helper {
    . (Join-Path $ScriptsDir 'device-portal.ps1')
    $relativeId = 'PocketMail.Mail_2n7kbm4x0d6ng!App'
    $expected = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($relativeId))
    Assert-Equal $expected (ConvertTo-Base64Text -Text $relativeId) 'UTF-8 Base64 matches .NET'

    $arg = ConvertTo-Base64UrlArgument -Text $relativeId
    Assert-Equal ([Uri]::EscapeDataString($expected)) $arg 'argument is URL-escaped Base64'
    $decoded = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String([Uri]::UnescapeDataString($arg)))
    Assert-Equal $relativeId $decoded 'argument round-trips through Base64 + unescape'

    # '>>>' produces Base64 containing '+', which must be percent-encoded for a query string.
    $plusArg = ConvertTo-Base64UrlArgument -Text '>>>'
    Assert-Match $plusArg '%2B' 'plus sign in Base64 is percent-encoded'
    Assert-False ($plusArg -match '\+') 'no raw plus sign remains in the query argument'
}

function Test-PortalCliValidation {
    $dir = New-TestDir
    $r = Invoke-SkillScript 'device-portal.ps1' @()
    Assert-Equal 2 $r.ExitCode 'no arguments should exit 2'
    Assert-Match $r.Output 'ERROR: -Action'

    $r = Invoke-SkillScript 'device-portal.ps1' @('-Action', 'bogus', '-Phone', '127.0.0.1')
    Assert-Equal 2 $r.ExitCode 'unknown action should exit 2'
    Assert-Match $r.Output "unknown -Action 'bogus'"

    $noJar = Join-Path $dir 'missing.cookies.txt'
    $r = Invoke-SkillScript 'device-portal.ps1' @('-Action', 'info', '-Phone', '127.0.0.1', '-Jar', $noJar)
    Assert-Equal 1 $r.ExitCode 'missing cookie jar should exit 1 without touching the network'
    Assert-Match $r.Output 'Cookie jar not found'

    $r = Invoke-SkillScript 'device-portal.ps1' @('-Action', 'launch', '-Phone', '127.0.0.1', '-Jar', $noJar)
    Assert-Equal 2 $r.ExitCode 'launch without -AppId should exit 2'
    Assert-Match $r.Output '-AppId'
}

# ---------------------------------------------------------------------------
# ui-automation-helpers.ps1
# ---------------------------------------------------------------------------
function Test-UiAutomationHelpersLoad {
    . (Join-Path $ScriptsDir 'ui-automation-helpers.ps1')
    foreach ($name in @(
            'Initialize-UiAutomation', 'Get-AppWindow', 'Find-ElementById', 'Find-ElementByName',
            'Wait-ElementById', 'Get-ElementTexts', 'Set-ElementText', 'Invoke-Element',
            'Select-ComboItem', 'Click-Element', 'Click-Text', 'Save-Screenshot',
            'Get-NativeDialogs', 'Invoke-NativeDialogButton')) {
        Assert-True ($null -ne (Get-Command $name -ErrorAction SilentlyContinue)) ('missing helper function: ' + $name)
    }
    Assert-True ($null -ne ('W10mUiNative' -as [type])) 'W10mUiNative native helper type should be loaded'
    $dialogs = @(Get-NativeDialogs -ProcessId 999999)
    Assert-Equal 0 $dialogs.Count 'nonexistent PID yields no native dialogs'
    $res = Invoke-NativeDialogButton -ProcessId 999999 -TextContains 'OK'
    Assert-Match ([string]$res) '^NOTFOUND' 'clicking a dialog that does not exist returns NOTFOUND'
}

# ---------------------------------------------------------------------------
# Skill integrity (static checks)
# ---------------------------------------------------------------------------
function Test-SkillMdIntegrity {
    $skillMd = Join-Path $SkillRoot 'SKILL.md'
    Assert-True (Test-Path -LiteralPath $skillMd) 'SKILL.md exists'
    $text = [IO.File]::ReadAllText($skillMd, [Text.Encoding]::UTF8)

    $fmMatch = [regex]::Match($text, '(?s)\A---\s*\r?\n(.*?)\r?\n---')
    Assert-True $fmMatch.Success 'YAML frontmatter block exists'
    $fm = $fmMatch.Groups[1].Value
    Assert-Match $fm '(?m)^name:\s*\S' 'frontmatter has a name'
    Assert-Match $fm '(?m)^description:\s*\S' 'frontmatter has a description'
    Assert-True ($fm.Length -gt 100) 'frontmatter description should be substantial'

    $paths = [regex]::Matches($text, '`((?:references|scripts|templates|tests)/[^`\s]+)`') |
        ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique
    Assert-True (@($paths).Count -ge 5) 'SKILL.md should reference supporting files'
    foreach ($rel in $paths) {
        $clean = $rel.TrimEnd('/')
        $full = Join-Path $SkillRoot ($clean -replace '/', '\')
        Assert-True (Test-Path -LiteralPath $full) ('path mentioned in SKILL.md is missing: ' + $rel)
    }

    $ps1 = @(Get-ChildItem -LiteralPath $SkillRoot -Recurse -File -Filter '*.ps1')
    Assert-True ($ps1.Count -ge 5) 'expected at least 5 PowerShell files in the skill'
    foreach ($f in $ps1) {
        Assert-True (Test-FileHasBom $f.FullName) ('PowerShell file must be UTF-8 with BOM: ' + $f.FullName)
    }
}

function Test-TemplateValidity {
    $csprojPath = Join-Path $TemplatesDir 'UwpApp.csproj.template'
    $csproj = [IO.File]::ReadAllText($csprojPath, [Text.Encoding]::UTF8)
    $filled = [regex]::Replace($csproj, '\{\{[A-Za-z0-9_]+\}\}', 'Sample')
    try { [void][xml]$filled } catch { throw ('UwpApp.csproj.template is not well-formed XML after token replacement: ' + $_.Exception.Message) }

    Assert-Match $csproj '<TargetPlatformVersion Condition="''\$\(VisualStudioVersion\)'' == ''14\.0''">10\.0\.14393\.0</TargetPlatformVersion>' 'VS2015 targets SDK 14393'
    Assert-Match $csproj '<PRIResource Include="Strings\\zh-CN\\Resources\.resw"' 'zh-CN resw included'
    Assert-Match $csproj '<PRIResource Include="Strings\\en-US\\Resources\.resw"' 'en-US resw included'
    Assert-Match $csproj 'Condition="''\$\(VisualStudioVersion\)'' != ''14\.0''"' 'modern-MSBuild-only items are conditioned'

    $armGroup = [regex]::Match($csproj, '(?s)<PropertyGroup Condition="''\$\(Configuration\)\|\$\(Platform\)'' == ''Debug\|ARM''">(.*?)</PropertyGroup>').Groups[1].Value
    Assert-True ($armGroup.Length -gt 0) 'Debug|ARM PropertyGroup found'
    Assert-Match $armGroup '<UseDotNetNativeToolchain>true</UseDotNetNativeToolchain>' 'Debug|ARM uses .NET Native'

    $x86Group = [regex]::Match($csproj, '(?s)<PropertyGroup Condition="''\$\(Configuration\)\|\$\(Platform\)'' == ''Debug\|x86''">(.*?)</PropertyGroup>').Groups[1].Value
    Assert-True ($x86Group.Length -gt 0) 'Debug|x86 PropertyGroup found'
    Assert-Match $x86Group '<UseDotNetNativeToolchain>false</UseDotNetNativeToolchain>' 'Debug|x86 stays on CoreCLR'

    foreach ($tmpl in @('Package.appxmanifest.template', 'Default.rd.xml', 'Resources.resw.template')) {
        $p = Join-Path $TemplatesDir $tmpl
        $txt = [IO.File]::ReadAllText($p, [Text.Encoding]::UTF8)
        $filledXml = [regex]::Replace($txt, '\{\{[A-Za-z0-9_]+\}\}', 'Sample')
        try { [void][xml]$filledXml } catch { throw ($tmpl + ' is not well-formed XML after token replacement: ' + $_.Exception.Message) }
    }

    $manifest = [IO.File]::ReadAllText((Join-Path $TemplatesDir 'Package.appxmanifest.template'), [Text.Encoding]::UTF8)
    Assert-Match $manifest 'TargetDeviceFamily Name="Windows\.Mobile"' 'Windows.Mobile target family'
    Assert-Match $manifest 'MaxVersionTested="10\.0\.14393\.0"' 'MaxVersionTested 14393'
    Assert-Match $manifest 'internetClient' 'internetClient capability'

    $pj = [IO.File]::ReadAllText((Join-Path $TemplatesDir 'project.json'), [Text.Encoding]::UTF8) | ConvertFrom-Json
    Assert-Equal '5.1.0' $pj.dependencies.'Microsoft.NETCore.UniversalWindowsPlatform' 'UWP package version'
    Assert-Equal '4.0.0' $pj.dependencies.'System.Text.Encoding.CodePages' 'CodePages package version'
    Assert-True ($null -ne $pj.runtimes.'win10-arm-aot') 'win10-arm-aot runtime declared'

    $sln = [IO.File]::ReadAllText((Join-Path $TemplatesDir 'App.sln.template'), [Text.Encoding]::UTF8)
    Assert-Match $sln 'Microsoft Visual Studio Solution File, Format Version 12\.00' 'VS2015 sln header'
    Assert-Match $sln 'Debug\|ARM' 'sln has Debug|ARM configuration'

    $routing = [IO.File]::ReadAllText((Join-Path $TemplatesDir 'app-first-page-routing.cs.txt'), [Text.Encoding]::UTF8)
    Assert-Match $routing 'OnLaunched' 'routing snippet has OnLaunched'
    Assert-Match $routing 'RunAsync' 'routing snippet defers fallback navigation'
}

function Test-SkillHasNoPersonalData {
    # Real artifacts from the authoring session that must never ship in the skill.
    # Built from fragments so this test file does not contain the markers itself.
    $forbidden = @(
        ('d4W' + '9w7'),
        ('192.168.' + '2.6'),
        ('wdp_' + 'ok_'),
        ('243' + '628')
    )
    $files = @(Get-ChildItem -LiteralPath $SkillRoot -Recurse -File)
    foreach ($f in $files) {
        $txt = [IO.File]::ReadAllText($f.FullName, [Text.Encoding]::UTF8)
        foreach ($marker in $forbidden) {
            Assert-False ($txt.Contains($marker)) ("personal data marker '$marker' found in " + $f.FullName.Substring($SkillRoot.Length + 1))
        }
    }
}

# ---------------------------------------------------------------------------
# Runner
# ---------------------------------------------------------------------------
$allTests = @(
    'Test-EnsureUtf8BomAdds',
    'Test-EnsureUtf8BomCheckMode',
    'Test-EnsureUtf8BomQuiet',
    'Test-EnsureUtf8BomSkipsUtf16',
    'Test-ProbeEnvironmentReport',
    'Test-BuildScriptArgumentErrors',
    'Test-BuildArgumentList',
    'Test-BuildDiagnosticsParsing',
    'Test-PortalCookieParsing',
    'Test-PortalBase64Helper',
    'Test-PortalCliValidation',
    'Test-UiAutomationHelpersLoad',
    'Test-SkillMdIntegrity',
    'Test-TemplateValidity',
    'Test-SkillHasNoPersonalData'
)

$passed = 0; $failed = 0; $skipped = 0
$failures = New-Object System.Collections.Generic.List[string]

try {
    foreach ($name in $allTests) {
        if ($Filter -and $name -notmatch $Filter) { continue }
        try {
            & $name
            $passed++
            if (-not $Quiet) { Write-Output ("[PASS] " + $name) }
        }
        catch {
            $msg = $_.Exception.Message
            if ($msg -like 'SKIP:*') {
                $skipped++
                Write-Output ("[SKIP] {0} ({1})" -f $name, $msg.Substring(6).Trim())
            }
            else {
                $failed++
                $failures.Add($name) | Out-Null
                Write-Output ("[FAIL] {0}" -f $name)
                foreach ($line in ($msg -split "`r?`n")) { Write-Output ("       " + $line) }
            }
        }
    }
}
finally {
    Remove-Item -LiteralPath $script:TempRoot -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Output ''
Write-Output ("Skill tests: {0} passed, {1} failed, {2} skipped" -f $passed, $failed, $skipped)
if ($failed -gt 0) {
    Write-Output ("Failed: " + ($failures -join ', '))
    exit 1
}
if ($passed -eq 0) {
    Write-Output 'No tests were selected.'
    exit 1
}
exit 0
