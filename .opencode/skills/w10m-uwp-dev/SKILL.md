---
name: W10M UWP Development
description: >-
  Standardized workflow and hard-won rules for developing, building, deploying, testing and debugging
  UWP apps for Windows 10 Mobile (w10m, Windows Phone 10, Lumia) with Visual Studio 2015, MSBuild 14,
  Windows 10 SDK 14393 and C# 6. Use when a task targets Windows 10 Mobile / Windows Phone / w10m /
  VS2015 UWP / SDK 14393 / ARM .NET Native / project.json / Lumia deployment, or when hitting errors
  such as 0xc0000135 on a phone, CS1061 on ContentDialog.CloseButtonText, garbled Chinese literals,
  wrong first screen, or Device Portal pairing / REST verification.
  Also for Chinese requests about Windows 手机 / Windows 10 移动版 / W10M 应用开发 / VS2015 UWP / Lumia 真机部署调试.
---

# W10M UWP Development Skill

Target apps that must **build in Visual Studio 2015 (C# 6, SDK 14393)** and **run on Windows 10 Mobile
10586–15254 ARM32 Lumia devices**, while still being testable on a desktop x86 target.

Read this file first; follow the workflow gates in order. Deep detail lives in `references/`,
reusable scripts in `scripts/`, and known-good snippets in `templates/`.

## Hard rules (each one comes from a real failure)

1. **Probe the toolchain, never assume.** VS2015 is often installed at
   `C:\Program Files (x86)\Microsoft Visual Studio 14.0` even when `vswhere` / PATH only show newer VS.
   Run `scripts/probe-environment.ps1` first. Expected: devenv 14.0.25420.x (Update 3), MSBuild 14 at
   `C:\Program Files (x86)\MSBuild\14.0\Bin\MSBuild.exe`, Windows 10 SDK `10.0.14393.0`,
   `Microsoft.NETCore.UniversalWindowsPlatform 5.1.0` in the NuGet cache.
2. **Compile against 14393 reality, not against whatever SDK is newest.** When only a newer SDK is
   used for a quick build you will miss 14393 API gaps. Known 14393 trap: `ContentDialog.CloseButtonText`
   and `ContentDialog.DefaultButton` are `IContentDialog2` (later SDK) → use `PrimaryButtonText` /
   `SecondaryButtonText` only. Verify uncertain members against
   `%ProgramFiles(x86)%\Windows Kits\10\Include\10.0.14393.0\winrt\*.h` and with a real VS2015 build.
3. **C# 6 only** (`<LangVersion>6</LangVersion>`): no `out var`, tuples, `is Type x`, local functions,
   default literals, async `Main`, `using var`, records. `$""`, `?.`, `nameof` are fine.
4. **Every source file is UTF-8 with BOM** (Chinese Windows reads BOM-less files as GBK → garbled
   literals, broken XAML and test expectations). Run `scripts/ensure-utf8-bom.ps1` after edits; it
   includes `.ps1` helper scripts too.
5. **ARM Debug uses .NET Native** (`<UseDotNetNativeToolchain>true</UseDotNetNativeToolchain>`) for
   Debug|ARM and Release|ARM; include `Properties/Default.rd.xml` as Content. On a 15254.603 Lumia the
   CoreCLR ARM debug runtime exits at activation with `0xc0000135` (STATUS_DLL_NOT_FOUND); the
   .NET Native ARM build runs fine. Keep Debug|x86/x64 on CoreCLR for fast local loops.
6. **First screen is chosen in `App.OnLaunched`.** Never build page A and synchronously call
   `Frame.Navigate(page B)` inside `OnNavigatedTo` — the re-entrant navigation is ignored, the user
   sees the wrong first screen and startup does double work. Pick the start page from saved state, and
   defer any fallback redirect with `Dispatcher.RunAsync`. Do slow init (code pages, storage, network)
   lazily or asynchronously after the first frame; register `CodePagesEncodingProvider` in a lazy
   static constructor, not in `App`.
7. **Dual-mode project file.** VS2015 (VisualStudioVersion 14.0) restores packages from `project.json`
   + `project.lock.json`. Newer MSBuild restores conditional `PackageReference` items and needs
   `RuntimeIdentifiers` including `win10` plus a per-platform `RuntimeIdentifier` (`win10-x86`, ...).
   See `templates/UwpApp.csproj.template`. Use modern MSBuild only for x86/x64 verification; build and
   deploy ARM with VS2015 (new packaging tools reject ARM when target SDK > 22621).
8. **Test the real UI, not only unit tests.** Keep protocol/parsing code free of `Windows.*` APIs so a
   desktop test harness can link and test it (fake servers over loopback). Then run the real UWP app
   on the local x86 target against those fake servers and drive it with UI Automation; only then claim
   the flow works. Use Device Portal REST for the phone (launch/process/crash checks).
9. **Do not keep the phone screen on for long.** The AMOLED panel can burn in. Pairing only needs the
   current 6-character PIN (case-sensitive, changes each time Pair is pressed, expires); after pairing,
   the Wi-Fi Device Portal cookie (5 days) works without keeping the screen lit. Never ask the user to
   hold the screen awake for long; never use portal restart/shutdown endpoints.
10. **Report only what was verified, per target.** State explicitly what ran on x86 desktop, what on the
    phone, and what remains untested (real provider TLS login, file pickers, hardware back, ...).

## Workflow (phases and gates)

| # | Phase | Gate to pass before continuing | Details |
|---|-------|--------------------------------|---------|
| 0 | Recon | Toolchain, SDK 14393, packages, phone presence, emulator/Hyper-V state known | `references/environment-and-build.md` |
| 1 | Skeleton | csproj/project.json/manifest/Default.rd.xml/resw/sln/Assets in place, BOM applied | `templates/`, `references/environment-and-build.md` |
| 2 | Implement | C# 6 + 14393-compatible APIs; lazy startup; back button; error mapping; persistence via PasswordVault/LocalSettings | `references/api-compatibility-csharp6.md`, `references/pitfalls.md` |
| 3 | Core tests | Pure protocol/core tests + fake servers pass on desktop (`dotnet run`) | `references/workflow.md` |
| 4 | VS2015 build gate | MSBuild 14 builds Debug\|x86 and Debug\|ARM (.NET Native) without compiler errors (APPX0101 at CLI packaging is expected) | `scripts/build-vs2015.ps1` |
| 5 | Local UI gate | VS2015 deploys Debug\|x86 to 本地计算机; real app driven end-to-end with UIA + fake servers; test data cleaned; first screen after restart is clean | `references/local-ui-testing.md`, `scripts/ui-automation-helpers.ps1` |
| 6 | Device gate | VS2015 deploys Debug\|ARM to the Lumia, debugger stays "正在运行" (no 0xc0000135) | `references/environment-and-build.md` |
| 7 | Portal verification | Pair with **current** PIN; packages/processes/crash-dump checks; launch normally (no debugger) via taskmanager and confirm the process stays alive | `scripts/device-portal.ps1`, `references/device-portal.md` |
| 8 | Wrap-up | Temp processes stopped, debug session stopped, test account removed, README verified facts updated, git commit, residual risks listed | `references/verification-checklist.md` |

The full gate descriptions, commands, decision points and report template are in
`references/workflow.md`.

## Failure quick-reference

| Symptom | Cause | Fix |
|---------|-------|-----|
| `0xc0000135` / `-1073741515` when starting an ARM Debug app on phone | CoreCLR debug runtime fails on 15254.x | `UseDotNetNativeToolchain=true` for Debug\|ARM + `Default.rd.xml` |
| `CS1061 ContentDialog does not contain CloseButtonText` (VS2015) | `IContentDialog2` is newer than 14393 | Use `PrimaryButtonText` / `SecondaryButtonText` |
| First screen is the wrong page (e.g. empty inbox instead of setup), delayed splash | Re-entrant `Frame.Navigate` in `OnNavigatedTo` ignored; two page trees built | Choose start page in `App.OnLaunched`; defer fallback via `Dispatcher.RunAsync` |
| Chinese text `???` / garbled after VS2015 build | Source file saved without BOM | `scripts/ensure-utf8-bom.ps1`; reopen/reload solution |
| `byte[]` has no `LongLength`; `StackPanel`/`Grid` has no `IsEnabled`; `TextBox` has no `VerticalScrollBarVisibility` | UWP 5.1.0 surface is smaller than desktop .NET | `(long)arr.Length`; set `IsEnabled` on child controls; `ScrollViewer.VerticalScrollBarVisibility="Auto"` |
| MakePRI warning about missing resources for default language | Only one language's `.resw` present | Ship both `Strings\zh-CN\Resources.resw` and `Strings\en-US\Resources.resw`; include both as `PRIResource` |
| VS2015 build: `APPX0101` "需要签名密钥" | CLI Build includes packaging; no certificate configured | Expected from CLI; deploy from VS2015 IDE (layout registration needs no cert) or configure a pfx |
| VS2015 UI automation: `ElementNotAvailableException` / "无法识别的错误" / `ElementNotEnabledException` | VS busy (building, reloading, modal dialog) | Wait and retry; enumerate native `#32770` windows via Win32 `EnumWindows`/`SendMessage(BM_CLICK)` for modal dialogs |
| Device Portal pair returns 403 | PIN expired, changed, wrong case, or pairing dialog closed | Ask for the PIN currently displayed on the phone's Pair screen; POST immediately |
| Device Portal POST returns 411 | No `Content-Length` (curl `-X POST` without body) | Send an empty file: `--data-binary "@empty.bin"` |
| Device Portal `/api/os/info` 307 to `/authenticate.htm` | No/expired auth cookie | Pair again; use the cookie jar on every request |
| App process seen briefly then gone after taskmanager launch | First launch right after deployment can be transient | Retry launch; poll processes; compare with a system app; check `CrashDumps` |
| UI clicks miss / hit another window | PowerShell is DPI-unaware at 150% scaling | Call `SetProcessDPIAware()` before UIA/screenshot/SetCursorPos (use `scripts/ui-automation-helpers.ps1`) |
| W10M emulator cannot be installed/run | Windows 11 Home has no Hyper-V Platform (`vmms`) | Use local x86 target + real Lumia 950; do not waste time on the emulator |
| VS2015 UWP build: `System.Security.Cryptography` / `RandomNumberGenerator` not found | UWP 5.1.0 surface is smaller than desktop .NET | Use a self-contained SHA-256 (verify against RFC 7636) and `Guid.NewGuid().ToByteArray()` for random bytes, or add an explicit package |
| VS2015 build: `WebAuthenticationResult` has no `ErrorDetail` | 14393 member set is smaller | Use `ResponseStatus` / `ResponseData` / `ResponseError` only |
| New `.cs` file "not found" in VS2015 or desktop tests | Old-style csproj and the test csproj list Compile items explicitly | Add the file to `PocketMail.csproj` `<Compile>` and to `tests\ProtocolTests\ProtocolTests.csproj` links |
| Local x86 registered app cannot connect to 127.0.0.1 fake server | Normal UWP launch has no loopback exemption (only VS debug does) | `cmd /c "CheckNetIsolation.exe LoopbackExempt -a -n=<lowercase-pfn>"`; remove with `-d` after tests |
| Local app still runs old code after rebuild | Old `AppX` registration or `dotnet run --no-build` stale binary | Remove old package, `Add-AppxPackage -Register <bin\x86\Debug\AppxManifest.xml>`; rebuild test project before running its exe |
| Phone intermittently freezes at the first screen, no crash dump | Synchronous `PasswordVault`/storage or `SemaphoreSlim.Wait()` on the UI thread before first frame | Keep first-screen work to LocalSettings checks; render first, then `await Task.Delay(40)`; move storage to `Task.Run` with COM fallback; use `*Async` + `WaitAsync` only; add generation guards and visible error/retry |
| List refreshed but title/toggle still behave as the old mode | State reset only replaced collections, not mode fields | Centralize selection state in one setter that updates fields and raises property change notifications |

More details and extra pitfalls: `references/pitfalls.md`.

## Supporting files

- `references/workflow.md` — full phase/gate workflow, commands, evidence and report template.
- `references/environment-and-build.md` — toolchain probing, dual-mode csproj/project.json, build commands, VS2015 IDE deployment automation notes, emulator/Hyper-V facts.
- `references/api-compatibility-csharp6.md` — C# 6 limits, verified 14393/UWP 5.1.0 API surface, XAML/W10M UI rules, storage and lifecycle.
- `references/device-portal.md` — pairing and REST API reference with verified endpoints and response fields.
- `references/local-ui-testing.md` — local x86 UIA self-testing, DPI caveats, fake-server pattern, cleanup.
- `references/pitfalls.md` — troubleshooting table (more than the quick reference above).
- `references/verification-checklist.md` — definition of done, evidence matrix, report template.
- `scripts/probe-environment.ps1` — detect VS2015/MSBuild 14/SDK 14393/packages/emulator/phone.
- `scripts/ensure-utf8-bom.ps1` — add or check UTF-8 BOM.
- `scripts/build-vs2015.ps1` — VS2015 (or modern) MSBuild wrapper with UWP-aware error interpretation.
- `scripts/device-portal.ps1` — pair, info, packages, processes, launch, watch, stop, dumps via curl + cookie jar.
- `scripts/ui-automation-helpers.ps1` — DPI-aware UWP UI automation helpers (UIA + read-only clicks + screenshots).
- `templates/` — dual-mode csproj, project.json, Package.appxmanifest, Default.rd.xml, resw, first-page routing snippet, sln.
- `tests/Invoke-SkillTests.ps1` — self-contained unit tests for this skill's scripts, templates and integrity.

Use the scripts from the skill directory (paths are relative to this `SKILL.md`); do not copy them into
the target repo unless the user asks for that.

## Testing this skill

After editing any script, template or this file, run the skill's own unit tests from the skill directory:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tests\Invoke-SkillTests.ps1
```

They need only Windows PowerShell 5.1 — no Pester, network, phone or VS2015 (host-dependent checks adapt).
Exit code 0 means every test passed; use `-Filter <regex>` to run a subset. The same suite runs in the
repository's GitHub Actions workflow (`skill-tests`).
