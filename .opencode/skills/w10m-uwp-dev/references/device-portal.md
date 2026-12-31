# Windows Device Portal（W10M）配对与 REST API

在 Windows 10 Mobile 15254.603（Lumia 950）上实测过的 Device Portal 接口速查。
`scripts/device-portal.ps1` 封装了常用动作；本文件说明原理、字段与坑。

---

## 1. 地址与前提

- 手机端开启：设置 → 更新和安全 → 开发者选项 → 开发人员模式 + 设备发现 + Device Portal（按提示重启）。
- **Wi-Fi 访问**：`https://<手机IP>`（自签证书，`curl -k`）。实测 `https://192.168.2.6` 可配对成功（IP 以现场为准）。
- **USB 访问**：`IpOverUsbSvc` 在本机监听 `127.0.0.1:10080`，HTTP 307 重定向到 `https://127.0.0.1:10443`。
  实测端口可达，但**配对请求返回 403**；优先用 Wi-Fi。
- 需要与手机同一网段、无客户端隔离；手机熄屏/锁屏后 Wi-Fi Portal 可能断开（保持充电、屏幕短时点亮即可，不要长时间亮屏以免 AMOLED 烧屏）。
- 浏览器打开 `https://<手机IP>` 可看到 Portal 页面；认证失败时 API 返回 307 → `/authenticate.htm`。

---

## 2. 配对流程（PIN）

1. 在手机上打开 Device Portal 的 **Pair（配对）** 页面，页面会显示一个 6 位、**区分大小写、字母数字混合**的 PIN（如 `d4W9w7`）。
   每次点 Pair 都会变，且会过期。
2. **必须由用户实时提供当前 PIN**。不要复用 `PIN.txt` 或历史值——旧 PIN 会得到 `403`。
3. 客户端流程（curl 版）：

```powershell
$phone = '192.168.2.6'; $pin = '<current pin>'; $jar = "$env:TEMP\w10m-<phone>.cookies.txt"
$empty = "$env:TEMP\opencode\empty.bin"; if (!(Test-Path $empty)) { [IO.File]::WriteAllBytes($empty, @()) }

# 1) 取得 CSRF-Token cookie
curl.exe -k -s -c $jar -o NUL "https://$phone/"
$csrf = (Select-String -Path $jar -Pattern 'CSRF-Token\s+(\S+)' | Select-Object -First 1).Matches[0].Groups[1].Value

# 2) 配对：POST，带 X-CSRF-Token 头 + 空 body（Content-Length: 0）
curl.exe -k -s -b $jar -c $jar -o "$env:TEMP\opencode\pair.out" -w "%{http_code}" `
  -H "X-CSRF-Token: $csrf" -X POST --data-binary "@$empty" `
  "https://$phone/api/authorize/pair?pin=$pin&persistent=1"
```

  - 成功：HTTP **200**，响应带 `Set-Cookie: WMID=...; Path=/; Domain=<phone>; Max-Age=432000`（约 5 天）。
  - 失败：`403`（PIN 错/过期/弹窗已关），`411`（没有 body/Content-Length），`307`（跳到认证页=无 cookie）。
  - 也可以不带 `persistent=1` 先做临时配对；`persistent=1` 便于后续脚本复用 jar。
  - **cookie jar 含有登录令牌，放在 `%TEMP%`，不要提交进仓库、不要贴进日志/报告。**

4. 所有后续请求：

```powershell
curl.exe -k -s -b $jar "https://$phone/api/os/info"
```

---

## 3. 请求规则

| 规则 | 说明 |
|---|---|
| 认证 | 请求必须携带 `WMID` cookie（用 `-b <jar>`） |
| CSRF | **非 GET** 请求（POST/DELETE）必须带 `X-CSRF-Token: <CSRF-Token cookie 的值>`；否则会被拒绝 |
| POST body | 必须显式 Content-Length（哪怕 0）。curl 用 `--data-binary "@empty.bin"`；不要只写 `-X POST`（会 411） |
| URL 中的 `+` `/` `=` | `appid` / `package` 是 Base64，必须 URL 转义（`[Uri]::EscapeDataString`）；例如 `+` 不转义会变空格导致 400/解码错 |
| 未认证 | 返回 307 到 `/authenticate.htm`；重新配对 |
| 手机端限制 | Mobile 15254 上许多桌面版端点返回 404（见下）；没有屏幕截图/模拟点击 API |
| 安全 | 绝不调用 `control/restart`、`control/shutdown`（会重启/关闭用户手机） |

Base64 计算（UTF-8）：

```powershell
function B64([string]$s){ [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($s)) }
# appid 用 PackageRelativeId：PocketMail.Mail_2n7kbm4x0d6ng!App
# package 用 PackageFullName：PocketMail.Mail_1.0.0.0_arm__2n7kbm4x0d6ng
```

---

## 4. 已验证端点（Mobile 15254.603）

### 4.1 `GET /api/os/info`

```json
{"ComputerName":"Windows-Phone","Language":"zh-Hans-CN","OsEdition":"MobileCoreProd","OsEditionId":104,"OsVersion":"15254.603.armfre.feature2_rs3svc.200106-1633"}
```

### 4.2 `GET /api/os/devicefamily`

```json
{"DeviceType":"Windows.Mobile"}
```

### 4.3 `GET /api/power/battery`

返回 `AcOnline`、`BatteryPresent`、`Charging`、`RemainingCapacity`、`MaximumCapacity` 等。实测满电 11600/11600、AC 在线。

### 4.4 `GET /api/app/packagemanager/packages`

响应形如 `{"InstalledPackages":[...]}`，每个元素字段：

`AppListEntry, CanUninstall, IsXAP, Name, PackageFamilyName, PackageFullName, PackageOrigin, PackageRelativeId, Publisher, UninstallDeniedReason, Version{Build,Major,Minor,Revision}, RegisteredUsers`

- **只列应用包**，不列框架包（CoreRuntime / VCLibs 等不在其中）。
- 启动/停止需要的两个 ID 都来自这里：`PackageRelativeId`（如 `PocketMail.Mail_2n7kbm4x0d6ng!App`）与 `PackageFullName`（如 `PocketMail.Mail_1.0.0.0_arm__2n7kbm4x0d6ng`）。
- 实测该端点返回 141 个包；`Name` 是显示名（如“轻邮”）。

### 4.5 `GET /api/resourcemanager/processes`

响应 `{"Processes":[...]}`，字段：

`CPUUsage, ImageName, PageFileUsage, PrivateWorkingSet, ProcessId, SessionId, UserName, VirtualSize, WorkingSetSize`

- 应用进程的 `ImageName` 一般是应用/程序集名（如 `PocketMail.exe`），与包名不完全一致——用 `-Filter` 子串匹配时先看全量列表，或用启动前后差集找出新进程。
- 实测存活样貌：`ProcessId 7228`，`SessionId 0`，`WorkingSetSize ≈ 44.5 MB`，`PrivateWorkingSet ≈ 7.4 MB`，`CPUUsage 0`。

### 4.6 `POST /api/taskmanager/app?appid=<b64(PackageRelativeId)>`

- 正常启动应用（**不带调试器**）。成功返回 200。
- 实测：部署后首次调用，进程可能在 2–4 秒内消失（瞬时现象）；**再次调用**后进程稳定存活 >20 秒。验证“正常启动不崩溃”时至少观察 15–20 秒。
- 启动后可用 `/api/resourcemanager/processes` 轮询；不要只凭 200 判断应用已正常驻留。

### 4.7 `DELETE /api/taskmanager/app?package=<b64(PackageFullName)>&forcestop=true`

- 强制结束应用。返回 200；之后 processes 列表中进程消失。
- 参数名是 `package`（不是 `appid`），值为完整包名（`PackageFullName`）的 Base64。

### 4.8 `GET /api/debug/dump/usermode/dumps`

- 响应 `{"CrashDumps":[]}`。空数组表示没有用户态崩溃转储——作为“启动过程无崩溃”的辅助证据（与进程存活一起看）。

### 4.9 在 Mobile 15254 上返回 404（不要依赖）

- `/api/wer/reports`
- `/api/featuremanager/features`
- `/api/app/packagemanager/state`

其它 Portal 前端 `rest.js` 里列出的端点（`filesystem/apps/knownfolders`、`filesystem/apps/files/file` 删除/重命名、
`debug/dump/crashcontrol`、`devicemanager/devices`、`wifi/interfaces`、`networking/ipconfig`、`etw/providers`、
`wpr/trace`、`power/...`、`resourcemanager/systemperf` WebSocket 等）在 15254 上多数可用性未验证，按需探索；
`control/restart`、`control/shutdown` 禁止调用。

---

## 5. 用 Device Portal 能做与不能做的验证

**能做（已实测）**

- 确认手机 OS 版本/设备族/语言/电池状态。
- 确认目标应用已安装，拿到 `PackageFullName` 与 `PackageRelativeId`。
- 不通过 VS 调试器启动应用并观察进程是否存活、资源占用、是否存在崩溃转储。
- 强制结束应用；读取进程列表；判断部署后的应用是否能独立激活。

**不能做**

- 不能截图、不能点击/滑动手机 UI、不能读取应用页面内容。
- 不能验证登录、列表加载、发送等界面流程——这些靠本地 x86 UIA（见 `local-ui-testing.md`）+ 用户目视确认。
- 不能获取框架包/依赖列表（`packagemanager/packages` 不含框架包）。

---

## 6. 故障排查

| 现象 | 原因 | 处理 |
|---|---|---|
| 配对返回 403 | PIN 错/过期/大小写错/配对弹窗已关/用了旧 PIN | 请用户在手机 Pair 界面现取一个 PIN，立即 POST |
| 配对返回 411 | POST 没有 Content-Length / 没发 body | `--data-binary "@empty.bin"`，确保空文件存在 |
| GET 返回 307 → `/authenticate.htm` | 没有有效 WMID cookie（jar 路径不对或过期） | 重新配对；确认后续请求都带 `-b $jar` |
| 非 GET 返回 403/400 且提示 CSRF | 没带 `X-CSRF-Token` 或值不对 | 先 `GET /` 刷新 CSRF-Token cookie，再读 jar 里最新值 |
| POST 返回 400 | Base64 里 `+` `/` `=` 未转义 | `[Uri]::EscapeDataString($b64)` |
| 应用启动后立刻消失 | 部署后首次启动瞬时/激活失败 | 重试一次并轮询进程；对照 CrashDumps；必要时查 VS 调试器输出 |
| 手机 IP 连不上 | 不在同一 Wi-Fi、手机锁屏断连、Portal 未开 | 同网段；短时点亮屏幕；用 USB 端口兜底（可能 403） |
| Portal 正常但电脑无网络反应 | 代理/拦截 | curl 加 `--noproxy '*'` 或确认 NO_PROXY 包含手机 IP |
