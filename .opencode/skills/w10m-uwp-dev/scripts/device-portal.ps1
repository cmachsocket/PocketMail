<#
.SYNOPSIS
  Windows 10 Mobile Device Portal helper (pair, info, packages, processes, launch, watch, stop, dumps).

.DESCRIPTION
  Uses curl.exe and a Netscape cookie jar (CSRF-Token + WMID). Designed for Mobile 15254,
  where taskmanager launch + process polling + crash dump listing are verified to work.

  - Pairing needs the CURRENT 6-character PIN shown on the phone's Pair page (case-sensitive,
    changes every time Pair is pressed, expires). Ask the user for it; never reuse old PINs.
  - After pairing, the jar holds WMID for about 5 days (persistent=1).
  - Non-GET requests send X-CSRF-Token and an explicit empty body (avoids HTTP 411).
  - The cookie jar contains an auth token: keep it in %TEMP%, never commit it.
  - Never use portal restart/shutdown APIs; this script intentionally exposes none.

.PARAMETER Action
  pair | info | packages | processes | launch | watch | stop | dumps

.PARAMETER Phone
  Phone IP/host for Wi-Fi portal (e.g. 192.168.1.50). Required for every action.

.PARAMETER Pin
  Current Pair PIN (pair action only).

.PARAMETER Jar
  Cookie jar path. Default: %TEMP%\w10m-portal-<phone>.cookies.txt

.PARAMETER Filter
  Regex filter for packages (name/publisher/family/full name) or processes (ImageName).
  Required for watch (e.g. -Filter PocketMail).

.PARAMETER AppId
  PackageRelativeId (e.g. App_xxx!App) for launch.

.PARAMETER Package
  PackageFullName (e.g. App_1.0.0.0_arm__xxx) for stop.

.PARAMETER Seconds
  Watch duration (default 20).

.PARAMETER IntervalMs
  Watch poll interval (default 1000).

.EXAMPLE
  .\device-portal.ps1 -Action pair -Phone 192.168.1.50 -Pin Ab3xY9

.EXAMPLE
  .\device-portal.ps1 -Action info -Phone 192.168.1.50

.EXAMPLE
  .\device-portal.ps1 -Action launch -Phone 192.168.1.50 -AppId 'App_2n7kbm4x0d6ng!App'

.EXAMPLE
  .\device-portal.ps1 -Action watch -Phone 192.168.1.50 -Filter PocketMail -Seconds 20
#>
[CmdletBinding()]
param(
    [string]$Action = '',

    [string]$Phone = '',

    [string]$Pin = '',

    [string]$Jar = '',

    [string]$Filter = '',

    [string]$AppId = '',

    [string]$Package = '',

    [int]$Seconds = 20,

    [int]$IntervalMs = 1000
)

$ErrorActionPreference = 'Stop'

function ConvertTo-Base64Text {
    param([string]$Text)
    return [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($Text))
}

function ConvertTo-Base64UrlArgument {
    param([string]$Text)
    return [Uri]::EscapeDataString((ConvertTo-Base64Text -Text $Text))
}

function Read-PortalCookieJar {
    # Pure Netscape cookie-jar parser. Returns objects: Name, Value, Domain, Path, Secure, HttpOnly.
    param([string]$JarPath)
    $cookies = New-Object System.Collections.Generic.List[object]
    if (-not (Test-Path -LiteralPath $JarPath)) { return $cookies.ToArray() }
    foreach ($line in [IO.File]::ReadAllLines($JarPath)) {
        $l = $line
        if ($null -eq $l) { continue }
        $httpOnly = $false
        if ($l.StartsWith('#HttpOnly_')) { $httpOnly = $true; $l = $l.Substring('#HttpOnly_'.Length) }
        elseif ($l.StartsWith('#') -or $l.Trim().Length -eq 0) { continue }
        $parts = $l -split "`t"
        if ($parts.Length -lt 7) { continue }
        $cookies.Add([pscustomobject]@{
                Domain   = $parts[0]
                Path     = $parts[2]
                Secure   = ($parts[3] -eq 'TRUE')
                Name     = $parts[5]
                Value    = $parts[6]
                HttpOnly = $httpOnly
            })
    }
    return $cookies.ToArray()
}

function Get-CookieValue {
    param([string]$JarPath, [string]$Name)
    if (-not (Test-Path -LiteralPath $JarPath)) { return $null }
    $cookies = @(Read-PortalCookieJar -JarPath $JarPath)
    foreach ($c in $cookies) {
        if ($c.Name -eq $Name) { return $c.Value }
    }
    return $null
}

function Invoke-Curl {
    param([string[]]$Arguments)
    $out = & curl.exe @Arguments 2>&1
    $codeText = ($out | Select-Object -Last 1)
    $code = 0
    [void][int]::TryParse(($codeText -as [string]).Trim(), [ref]$code)
    return [pscustomobject]@{ Code = $code; Raw = ($out -join "`n") }
}

function Invoke-Portal {
    param(
        [ValidateSet('GET', 'POST', 'DELETE')]
        [string]$Method,
        [string]$PathAndQuery,
        [switch]$AllowRedirectless
    )

    if (-not (Test-Path -LiteralPath $Jar)) {
        throw ("Cookie jar not found: {0}. Pair first with -Action pair." -f $Jar)
    }
    $bodyFile = Join-Path $tmpDir ("w10m-body-{0}.tmp" -f $PID)
    $url = $base + $PathAndQuery
    $common = @('-k', '-s', '-S', '--noproxy', '*', '-m', '30', '-o', $bodyFile, '-w', '%{http_code}')

    if ($Method -eq 'GET') {
        $argsList = @('-b', $Jar) + $common + @($url)
        $r = Invoke-Curl -Arguments $argsList
    }
    else {
        $token = Get-CookieValue -JarPath $Jar -Name 'CSRF-Token'
        if (-not $token) {
            # refresh token cookie by loading the root page
            $refresh = @('-k', '-s', '-S', '--noproxy', '*', '-m', '30', '-c', $Jar, '-b', $Jar, '-o', $bodyFile, '-w', '%{http_code}', ($base + '/'))
            [void](Invoke-Curl -Arguments $refresh)
            $token = Get-CookieValue -JarPath $Jar -Name 'CSRF-Token'
        }
        if (-not $token) { throw 'CSRF-Token cookie missing; pair again.' }
        $argsList = @('-k', '-s', '-S', '--noproxy', '*', '-m', '30', '-b', $Jar, '-c', $Jar,
            '-H', ("X-CSRF-Token: " + $token), '-X', $Method, '--data-binary', ("@" + $emptyFile),
            '-o', $bodyFile, '-w', '%{http_code}', $url)
        $r = Invoke-Curl -Arguments $argsList
    }

    $body = ''
    if (Test-Path -LiteralPath $bodyFile) {
        try { $body = [IO.File]::ReadAllText($bodyFile, [Text.Encoding]::UTF8) } catch { $body = '' }
        Remove-Item -LiteralPath $bodyFile -Force -ErrorAction SilentlyContinue
    }

    if ($r.Code -eq 0) {
        throw ("curl failed (connection/TLS error): {0}" -f $r.Raw)
    }
    if ($r.Code -eq 307 -or $r.Code -eq 302) {
        throw ("Not authenticated (HTTP {0}, redirect to authenticate page). Pair again or check jar: {1}" -f $r.Code, $Jar)
    }
    return [pscustomobject]@{ Code = $r.Code; Body = $body }
}

function Get-JsonBody {
    param($Response, [string]$What)
    if ($Response.Code -ne 200) {
        $snippet = $Response.Body
        if ($snippet.Length -gt 300) { $snippet = $snippet.Substring(0, 300) + '...' }
        throw ("{0}: HTTP {1} {2}" -f $What, $Response.Code, $snippet)
    }
    return ($Response.Body | ConvertFrom-Json)
}

function Format-MB {
    param($Bytes)
    if ($null -eq $Bytes) { return 'n/a' }
    return ("{0:N1} MB" -f ([double]$Bytes / 1MB))
}

function Get-ProcessList {
    $resp = Invoke-Portal -Method GET -PathAndQuery '/api/resourcemanager/processes'
    $json = Get-JsonBody -Response $resp -What 'processes'
    return @($json.Processes)
}

if ($MyInvocation.InvocationName -ne '.') {
    $validActions = @('pair', 'info', 'packages', 'processes', 'launch', 'watch', 'stop', 'dumps')
    if (-not $Action -or -not $Phone) {
        Write-Output 'ERROR: -Action <pair|info|packages|processes|launch|watch|stop|dumps> and -Phone <ip-or-host> are required.'
        exit 2
    }
    if ($validActions -notcontains $Action) {
        Write-Output ("ERROR: unknown -Action '{0}'. Valid actions: {1}" -f $Action, ($validActions -join ', '))
        exit 2
    }
    if ($Seconds -lt 1) { $Seconds = 1 }
    if ($IntervalMs -lt 200) { $IntervalMs = 200 }

    $curl = Get-Command curl.exe -ErrorAction SilentlyContinue
    if (-not $curl) {
        Write-Output 'ERROR: curl.exe not found (Windows 10 1803+ ships it). Cannot continue.'
        exit 2
    }

    $tmpDir = Join-Path $env:TEMP 'opencode'
    if (-not (Test-Path -LiteralPath $tmpDir)) { [void](New-Item -ItemType Directory -Path $tmpDir -Force) }
    $emptyFile = Join-Path $tmpDir 'empty.bin'
    if (-not (Test-Path -LiteralPath $emptyFile)) { [IO.File]::WriteAllBytes($emptyFile, @()) }
    elseif ((Get-Item -LiteralPath $emptyFile).Length -ne 0) { [IO.File]::WriteAllBytes($emptyFile, @()) }

    $hostForFile = ($Phone -replace '[^\w\.-]', '_')
    if (-not $Jar) { $Jar = Join-Path $env:TEMP ("w10m-portal-{0}.cookies.txt" -f $hostForFile) }
    $base = "https://$Phone"

try {
    switch ($Action) {

        'pair' {
            if (-not $Pin) { Write-Output 'ERROR: -Pin is required for pair (current PIN shown on the phone Pair page).'; exit 2 }
            if (Test-Path -LiteralPath $Jar) { Remove-Item -LiteralPath $Jar -Force }
            $bodyFile = Join-Path $tmpDir ("w10m-body-{0}.tmp" -f $PID)

            # 1) GET / with -c to obtain CSRF-Token cookie
            $args1 = @('-k', '-s', '-S', '--noproxy', '*', '-m', '30', '-c', $Jar, '-o', $bodyFile, '-w', '%{http_code}', ($base + '/'))
            $r1 = Invoke-Curl -Arguments $args1
            Remove-Item -LiteralPath $bodyFile -Force -ErrorAction SilentlyContinue
            if ($r1.Code -eq 0) { Write-Output ("ERROR: cannot reach {0}: {1}" -f $base, $r1.Raw); exit 1 }

            $token = Get-CookieValue -JarPath $Jar -Name 'CSRF-Token'
            if (-not $token) { Write-Output 'ERROR: CSRF-Token cookie was not issued by the portal root page.'; exit 1 }

            # 2) POST pair with a fresh empty body and the CSRF header
            $pairUrl = $base + '/api/authorize/pair?pin=' + [Uri]::EscapeDataString($Pin) + '&persistent=1'
            $args2 = @('-k', '-s', '-S', '--noproxy', '*', '-m', '30', '-b', $Jar, '-c', $Jar,
                '-H', ("X-CSRF-Token: " + $token), '-X', 'POST', '--data-binary', ("@" + $emptyFile),
                '-o', $bodyFile, '-w', '%{http_code}', $pairUrl)
            $r2 = Invoke-Curl -Arguments $args2
            $pairBody = ''
            if (Test-Path -LiteralPath $bodyFile) { $pairBody = [IO.File]::ReadAllText($bodyFile, [Text.Encoding]::UTF8); Remove-Item -LiteralPath $bodyFile -Force -ErrorAction SilentlyContinue }

            Write-Output ("Pair HTTP status: {0}" -f $r2.Code)
            if ($r2.Code -eq 200) {
                $wmid = Get-CookieValue -JarPath $Jar -Name 'WMID'
                if ($wmid) {
                    Write-Output ("PAIR OK. WMID cookie stored in: " + $Jar)
                    exit 0
                }
                Write-Output 'HTTP 200 but no WMID cookie was stored. Check the portal / try again.'
                exit 1
            }
            elseif ($r2.Code -eq 403) {
                Write-Output 'PAIR FAILED (403): PIN is wrong, expired, wrong case, or the Pair dialog was closed. Ask the user for the CURRENT PIN and retry immediately.'
            }
            elseif ($r2.Code -eq 411) {
                Write-Output 'PAIR FAILED (411): body/Content-Length missing. Ensure the empty helper file exists and retry.'
            }
            else {
                if ($pairBody.Length -gt 300) { $pairBody = $pairBody.Substring(0, 300) }
                Write-Output ("PAIR FAILED (HTTP {0}): {1}" -f $r2.Code, $pairBody)
            }
            exit 1
        }

        'info' {
            $os = Get-JsonBody -Response (Invoke-Portal -Method GET -PathAndQuery '/api/os/info') -What 'os/info'
            $fam = Get-JsonBody -Response (Invoke-Portal -Method GET -PathAndQuery '/api/os/devicefamily') -What 'os/devicefamily'
            $bat = Get-JsonBody -Response (Invoke-Portal -Method GET -PathAndQuery '/api/power/battery') -What 'power/battery'
            Write-Output ("ComputerName : {0}" -f $os.ComputerName)
            Write-Output ("OsVersion    : {0}" -f $os.OsVersion)
            Write-Output ("OsEdition    : {0}" -f $os.OsEdition)
            Write-Output ("Language     : {0}" -f $os.Language)
            Write-Output ("DeviceType   : {0}" -f $fam.DeviceType)
            Write-Output ("Battery      : AC online={0}, charging={1}, remaining={2}, max={3}" -f $bat.AcOnline, $bat.Charging, $bat.RemainingCapacity, $bat.MaximumCapacity)
            exit 0
        }

        'packages' {
            $json = Get-JsonBody -Response (Invoke-Portal -Method GET -PathAndQuery '/api/app/packagemanager/packages') -What 'packages'
            $all = @($json.InstalledPackages)
            $sel = $all
            if ($Filter) { $sel = @($all | Where-Object { $_.Name -match $Filter -or $_.PackageFamilyName -match $Filter -or $_.PackageFullName -match $Filter -or $_.Publisher -match $Filter }) }
            foreach ($p in $sel) {
                Write-Output ("{0} | v{1}.{2}.{3}.{4} | family={5} | full={6} | relativeId={7} | origin={8} | canUninstall={9}" -f `
                    $p.Name, $p.Version.Major, $p.Version.Minor, $p.Version.Build, $p.Version.Revision, `
                    $p.PackageFamilyName, $p.PackageFullName, $p.PackageRelativeId, $p.PackageOrigin, $p.CanUninstall)
            }
            Write-Output ("Total installed app packages: {0}; matched: {1} (framework packages are not listed by this endpoint)" -f $all.Count, $sel.Count)
            exit 0
        }

        'processes' {
            $procs = Get-ProcessList
            $sel = $procs
            if ($Filter) { $sel = @($procs | Where-Object { $_.ImageName -match $Filter }) }
            $sel = @($sel | Sort-Object -Property WorkingSetSize -Descending)
            foreach ($p in $sel) {
                Write-Output ("pid={0} | {1} | WS={2} | privateWS={3} | CPU={4} | session={5}" -f $p.ProcessId, $p.ImageName, (Format-MB $p.WorkingSetSize), (Format-MB $p.PrivateWorkingSet), $p.CPUUsage, $p.SessionId)
            }
            Write-Output ("Total processes: {0}; matched: {1}" -f $procs.Count, $sel.Count)
            exit 0
        }

        'launch' {
            if (-not $AppId) { Write-Output 'ERROR: -AppId (PackageRelativeId, e.g. App_xxx!App) is required for launch.'; exit 2 }
            $path = '/api/taskmanager/app?appid=' + (ConvertTo-Base64UrlArgument -Text $AppId)
            $r = Invoke-Portal -Method POST -PathAndQuery $path
            Write-Output ("Launch {0} -> HTTP {1}" -f $AppId, $r.Code)
            if ($r.Code -ne 200) { if ($r.Body.Length -gt 300) { Write-Output $r.Body.Substring(0, 300) } else { Write-Output $r.Body }; exit 1 }
            Write-Output 'Launched without debugger. Note: the first launch right after deployment may disappear after 2-4 s; verify with -Action watch and retry once if needed.'
            exit 0
        }

        'watch' {
            if (-not $Filter) { Write-Output 'ERROR: -Filter (process name regex, e.g. PocketMail) is required for watch.'; exit 2 }
            $start = Get-Date
            $deadline = $start.AddSeconds($Seconds)
            $everSeen = $false
            $firstSeen = $null
            $lastInfo = $null
            $lastPrinted = ''
            while ($true) {
                $procs = Get-ProcessList
                $matches = @($procs | Where-Object { $_.ImageName -match $Filter } | Sort-Object -Property WorkingSetSize -Descending)
                $elapsed = [int]((Get-Date) - $start).TotalSeconds
                if ($matches.Count -gt 0) {
                    $everSeen = $true
                    if (-not $firstSeen) { $firstSeen = Get-Date }
                    $m = $matches[0]
                    $lastInfo = $m
                    $line = ("[t+{0,3}s] ALIVE pid={1} {2} WS={3} privateWS={4}" -f $elapsed, $m.ProcessId, $m.ImageName, (Format-MB $m.WorkingSetSize), (Format-MB $m.PrivateWorkingSet))
                }
                else {
                    $line = ("[t+{0,3}s] not found (filter: {1})" -f $elapsed, $Filter)
                }
                if ($line -ne $lastPrinted) { Write-Output $line; $lastPrinted = $line }
                if ((Get-Date) -ge $deadline) { break }
                Start-Sleep -Milliseconds $IntervalMs
            }
            $procsEnd = @((Get-ProcessList) | Where-Object { $_.ImageName -match $Filter })
            if ($procsEnd.Count -gt 0 -and $everSeen) {
                $aliveFor = [int](((Get-Date) - $firstSeen).TotalSeconds)
                Write-Output ("WATCH RESULT: ALIVE at end of {0}s window; first seen t+{1}s, alive span observed ~{2}s; pid={3} WS={4}" -f $Seconds, [int]($firstSeen - $start).TotalSeconds, $aliveFor, $lastInfo.ProcessId, (Format-MB $lastInfo.WorkingSetSize))
                exit 0
            }
            if ($everSeen) {
                Write-Output ("WATCH RESULT: process was seen but is NOT ALIVE at end of window (crashed, stopped, or transient). pid={0}" -f $lastInfo.ProcessId)
            }
            else {
                Write-Output 'WATCH RESULT: process never appeared. Check launch output / package relative id / deployment.'
            }
            exit 1
        }

        'stop' {
            if (-not $Package) { Write-Output 'ERROR: -Package (PackageFullName) is required for stop.'; exit 2 }
            $path = '/api/taskmanager/app?package=' + (ConvertTo-Base64UrlArgument -Text $Package) + '&forcestop=true'
            $r = Invoke-Portal -Method DELETE -PathAndQuery $path
            Write-Output ("Stop {0} -> HTTP {1}" -f $Package, $r.Code)
            if ($r.Code -ne 200) { if ($r.Body.Length -gt 300) { Write-Output $r.Body.Substring(0, 300) } else { Write-Output $r.Body }; exit 1 }
            exit 0
        }

        'dumps' {
            $r = Invoke-Portal -Method GET -PathAndQuery '/api/debug/dump/usermode/dumps'
            if ($r.Code -ne 200) { Write-Output ("dumps: HTTP {0} {1}" -f $r.Code, $r.Body); exit 1 }
            $json = $r.Body | ConvertFrom-Json
            $dumps = @($json.CrashDumps)
            Write-Output ("CrashDumps count: {0}" -f $dumps.Count)
            Write-Output $r.Body
            if ($dumps.Count -eq 0) { exit 0 } else { exit 1 }
        }
    }
}
catch {
    Write-Output ("ERROR: " + $_.Exception.Message)
    exit 1
}
}
