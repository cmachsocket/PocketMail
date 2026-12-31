# W10M UWP 开发工作流（完整版）

本文件是 `SKILL.md` 中阶段表的展开版：每一步都给出**做什么、用什么命令、过关标准（Gate）、留下什么证据**。
原则：先证明，再宣称；每个结论必须能对应到一次真实构建、一次真实运行或一个真实 API 响应。

```
Phase 0 环境侦察  →  Phase 1 骨架  →  Phase 2 实现  →  Phase 3 核心逻辑测试
      →  Phase 4 VS2015 构建门  →  Phase 5 本地 x86 UI 门  →  Phase 6 真机部署门
      →  Phase 7 Device Portal 验证  →  Phase 8 收尾与报告
```

---

## Phase 0 — 环境侦察（Gate 0）

**目标**：在写第一行代码之前，确定工具链、SDK、依赖包、测试目标（模拟器是否可用、是否有真机）的真实状态。

1. 运行侦察脚本（相对本 skill 目录）：
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File scripts/probe-environment.ps1
   ```
2. 人工确认以下关键项（脚本会输出 PASS/WARN/FAIL）：
   - VS2015 Update 3：`C:\Program Files (x86)\Microsoft Visual Studio 14.0\Common7\IDE\devenv.exe`（应为 14.0.25420.x）
   - MSBuild 14：`C:\Program Files (x86)\MSBuild\14.0\Bin\MSBuild.exe`
   - Windows 10 SDK `10.0.14393.0`：`%ProgramFiles(x86)%\Windows Kits\10\Include\10.0.14393.0`
   - NuGet 缓存中已有 `Microsoft.NETCore.UniversalWindowsPlatform 5.1.0`、`System.Text.Encoding.CodePages 4.0.0`
   - 是否有手机（Lumia）通过 USB / Wi-Fi 连接、是否启用 Device Portal
   - 模拟器/Hyper-V 状态：**Windows 家庭版（Home）没有 Hyper-V Platform（无 vmms / Microsoft-Hyper-V-All），W10M 模拟器无法运行**。不要在模拟器上浪费时间。
3. 根据侦察结果确定验证目标：
   - 有 VS2015 + 手机：完整流程（x86 本地 + ARM 真机 + Portal）。
   - 只有 VS2015 无手机：本地 x86 UI 验证 + ARM 编译通过；**不得声称真机运行验证**。
   - 完全没有 VS2015：无法满足“VS2015 可构建”目标，先报告并询问用户。

**证据**：`probe-environment.ps1` 输出摘要写入最终报告“环境”一节。

---

## Phase 1 — 项目骨架（Gate 1）

1. 从 `templates/` 生成最小 UWP 工程（或改造现有工程），至少包含：
   - `PocketMail.sln` 风格的标准 `.sln`（Format 12.00）
   - 双模式 `*.csproj`（见 `templates/UwpApp.csproj.template` 与 `references/environment-and-build.md`）
   - `project.json`（VS2015 / NuGet 3 使用；`project.lock.json` 由 VS 还原生成，**不要提交**）
   - `Package.appxmanifest`（Identity、PhoneIdentity、TargetDeviceFamily 同时含 Windows.Universal 与 Windows.Mobile、最小版本 10.0.10586.0、最大测试版本 10.0.14393.0、`internetClient`）
   - `Properties/Default.rd.xml`（作为 `Content` 包含）
   - `Strings/zh-CN/Resources.resw` **和** `Strings/en-US/Resources.resw`（两个都作为 `PRIResource`，缺一个会触发 MakePRI 警告）
   - `Assets/` 图标（Square44/71/150、Wide310x150、SplashScreen、StoreLogo）
   - `App.xaml(.cs)` 与起始页
2. 命名与标识：
   - `DisplayName` 用中文没有问题，但资源文件要齐全；`Identity Name` 建议 `AppName.Mail` 这类两段式。
   - `Package.appxmanifest` 的 `Publisher` 必须与签名证书一致（默认 `CN=PocketMail`）；IDE 部署不需要证书，CLI 打包会因 APPX0101 失败，这是预期的。
3. 跑一遍 BOM 规范化：
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File scripts/ensure-utf8-bom.ps1 -Path .
   ```
4. 用 VS2015 打开一次解决方案，让 NuGet 还原生成 `project.lock.json`（或在已有缓存的机器上由 VS 还原）。确认输出窗口无红色错误。

**Gate 1 通过标准**：MSBuild 14 至少能把空壳 Debug|x86 编译到编译阶段（APPX0101 可接受）；所有源码带 BOM。

---

## Phase 2 — 实现（Gate 2）

实现阶段遵循 `references/api-compatibility-csharp6.md`，要点：

- **C# 6**：`<LangVersion>6</LangVersion>`；禁止 `out var`、元组、模式匹配 `is Type x`、局部函数、`default` 字面量、`using var`、记录类型、`async Main`。
- **14393 API 现实**：不确定的成员先查
  `%ProgramFiles(x86)%\Windows Kits\10\Include\10.0.14393.0\winrt\*.h`，并最终以 VS2015 编译为准。已知坑见 `references/pitfalls.md`。
- **启动路径**：
  - 在 `App.OnLaunched` 里决定第一页（例如没有账户 → `AccountPage`，否则 `MainPage`），不要在页面 `OnNavigatedTo` 里同步 `Frame.Navigate` 重定向（会被忽略）。
  - 需要兜底重定向时用 `Dispatcher.RunAsync(CoreDispatcherPriority.Normal, ...)` 并只执行一次。
  - 慢初始化（代码页注册、读设置、网络）延后到第一帧之后；`Encoding.RegisterProvider(CodePagesEncodingProvider.Instance)` 放在用到它的类的静态构造函数里。
- **协议/解析/存储等纯逻辑**：不引用 `Windows.*`，放到独立文件/文件夹，方便桌面测试工程链接。
- **持久化**：设置用 `ApplicationData.Current.LocalSettings`（复合值用 `ApplicationDataCompositeValue`）；密码只用 `PasswordVault`（resource 字符串用应用名）；不要在设置里存明文密码。
- **生命周期**：`OnSuspending` 里保存正在编辑的草稿状态（至少保存即时草稿到 LocalSettings 或协议草稿）；`OnNavigatedTo` 里处理返回键（`SystemNavigationManager.BackRequested`）并有取消订阅。
- **错误呈现**：所有网络/认证异常映射成用户可读文案（IMAP/SMTP 服务器响应、授权码提示、超时、DNS 失败），不要直接弹异常堆栈。
- **测试数据/资源**：不要提交本地测试账号；测试代码与真机部署前清理。

**Gate 2 通过标准**：VS2015 Debug|x86 与 Debug|ARM（.NET Native）均**编译**通过（不是打包通过）；无新增警告（尤其是 MakePRI 与 rd.xml）。

---

## Phase 3 — 核心逻辑测试（Gate 3）

**目的**：在没有 UI / 没有 Windows 运行时的情况下验证协议、解析、状态机。

1. 桌面测试工程（示例：`tests/ProtocolTests` 控制台，`net10.0` 或本机可用版本，`<LangVersion>6</LangVersion>`，`<EnableDefaultCompileItems>false</EnableDefaultCompileItems>`，显式链接被测试的共享源文件）。
2. 本地假服务器：
   - IMAP：`TcpListener` 监听 127.0.0.1 随机端口，支持 LOGIN、LIST、SELECT、EXAMINE、FETCH（ENVELOPE/BODYSTRUCTURE/BODY[]/FLAGS/UID）、STORE、UID SEARCH/STORE/COPY/MOVE/EXPUNGE、APPEND、ID、CAPABILITY、STARTTLS 开关、UIDPLUS/MOVE 开关；默认邮箱含 Inbox/Sent/Drafts/Trash/Junk/Archive/中文文件夹。
   - SMTP：支持 EHLO、AUTH LOGIN/PLAIN、STARTTLS 开关、MAIL/RCPT/DATA、拒收收件人、错误码场景。
3. 断言覆盖：解析（头部编码、RFC 2047/2231、MIME 嵌套、HTML、时区日期）、登录/认证失败、分页与 UID、已读/星标、移动/删除/永久删除、追加草稿、发送、编码/换行、TLS（自签证书）。
4. 运行并记录结果：
   ```powershell
   dotnet run --project tests\ProtocolTests\ProtocolTests.csproj -c Release
   ```
   期望类似 `417 passed, 0 failed`（断言数按项目实际记录，不照抄）。
5. 给测试程序加 `--serve [imapPort] [smtpPort]` 模式：用同一套假服务器和种子数据给 Phase 5 的**真实 UWP 应用**用。默认账号固定为测试账号（如 `user@example.com` / `password123`）。

**Gate 3 通过标准**：所有断言通过、0 失败；测试过程中没有未处理异常；测试工程不依赖 Windows SDK。

---

## Phase 4 — VS2015 构建门（Gate 4）

```powershell
# x86（CoreCLR，本地 UI 验证用）；自动化验证优先带 -Rebuild，避开残留 PackageLayout
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/build-vs2015.ps1 -Project .\App\App.csproj -Configuration Debug -Platform x86 -Rebuild

# ARM（.NET Native，真机用）
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/build-vs2015.ps1 -Project .\App\App.csproj -Configuration Debug -Platform ARM -Rebuild
```

说明：

- 对 UWP 工程，VS2015 的 CLI 构建包含打包步骤，未配置证书时会报 `APPX0101: 需要为 ... 生成签名密钥`。脚本将其视为“仅签名缺失”，只要没有其它编译错误就算通过；`APPX4001`（AppxBundlePlatforms 未显式设置）是警告。
- **CLI 增量构建的残留布局问题**：若 VS2015 同时打开着解决方案，直接 `Build`（非 Rebuild）偶尔会在 `MakeAppx` 阶段报 `The mapping file can't be parsed` / `PackageLayout\entrypoint\<App>.exe` 不存在（`0x80070003`）。编译本身已成功，这是 `obj\...\PackageLayout` 残留状态造成的；加 `-Rebuild` 重跑即可复现到“仅 APPX0101”的稳定结果（已在 PocketMail Debug|x86 实测）。因此自动化验证优先用 `-Rebuild`。
- 若报缺少 `project.lock.json`：先用 VS2015 打开解决方案还原，或从同版本还原过的副本复制。
- 现代 MSBuild（VS2026 / MSBuild 18）可用于额外验证 x86/x64（双模式 csproj 自动切到 26100 SDK + PackageReference），但 **ARM 必须用 VS2015 构建/打包**。现代 MSBuild 的 ARM 打包会因目标 SDK 高于 22621 失败，这不算项目缺陷。
- 可选：`-Modern` 参数用本机现代 MSBuild 跑 Debug|x86、Debug|x64 做交叉检查。

**Gate 4 通过标准**：构建输出无 `error CS`/`error XLS`/`error MSB`；除 APPX0101/APPX4001 外无 error；记录 x86 与 ARM 的结果。

---

## Phase 5 — 本地 x86 UI 门（Gate 5）

**目的**：在不需要手机的情况下，用真实 UWP 应用 + 真实 XAML + 真实 UIA 把主流程走通。

1. 启动假服务器（后台进程，记录 PID 以便清理）：
   ```powershell
   $p = Start-Process dotnet -ArgumentList 'run','--project','tests\ProtocolTests\ProtocolTests.csproj','-c','Release','--','--serve' -PassThru -WindowStyle Hidden
   ```
2. 用 VS2015 把配置切到 `Debug|x86`，部署到“本地计算机”（F5 或通过 UIA 调用 调试→开始调试）。如果改用命令行，必须带调试器循环（例如 `devenv /debugexe`）或走 VS IDE；直接运行 exe 不具备 UWP 激活环境。
3. 用 `scripts/ui-automation-helpers.ps1` 驱动应用（先 `SetProcessDPIAware`）：
   - 通过标题找到 `ApplicationFrameWindow`（UWP 窗口标题 = 应用的 DisplayName，例如“轻邮”）。
   - 控件按 `AutomationId`（来自 `x:Name`）定位；输入框/密码框用 `ValuePattern.SetValue`；ComboBox 用 `ExpandCollapse.Expand` → 子项 `SelectionItemPattern.Select` → `Collapse`；CheckBox 用 `TogglePattern.Toggle`；按钮用 `InvokePattern.Invoke`。
   - `ListView` 行点击（`IsItemClickEnabled`）需要真实鼠标点击：`SetForegroundWindow` 后 `SetCursorPos` + `mouse_event` 在元素 UIA 边界中心点按；首次点击可能只是激活窗口，必要时点两次。
   - 断言以 `Get-Texts`（文本控件名称集合）与列表项文本为依据；每步可截图到 `%TEMP%`（不要提交）。
4. 至少覆盖的流程（按项目裁剪）：
   - 无账户启动 → 第一屏是设置/登录页（不是空收件箱）
   - 服务器预设自动填充；手动配置指向 `127.0.0.1:14300/25250`、无加密
   - 登录成功进入收件箱；未读加粗/未读条、星标、已读变灰、日期、头像
   - 打开邮件（详情渲染）、已读回写、星标切换后列表同步
   - 回复/转发预填、发送成功、Sent 中出现
   - 新写邮件发送、存草稿、草稿箱出现
   - 删除 → 已删除 → 永久删除 → 空状态
   - 错误密码 → 可读错误横幅（含授权码提示）
   - 移除账户 → 表单清空；停掉假服务器重启应用 → 第一屏为登录页且无残留数据
5. 清理：UI 里移除测试账户；停止假服务器进程；停止调试；确认 `settings.dat` 逻辑上无账户（不要因 ESE 文件残留字节误判）。

**Gate 5 通过标准**：上述流程在真实 x86 UWP 应用中逐步通过并记录；重启后第一屏正确。

---

## Phase 6 — 真机部署门（Gate 6）

1. 手机开发者模式、设备发现、Device Portal 打开；USB 连接；信任电脑配对（如需要）。
2. VS2015 选择 `Debug|ARM` → 目标设备（Lumia）→ 调试→开始调试。等待部署（Debug|ARM 走 .NET Native，1–2 分钟属正常）。
3. 观察是否出现 `0xc0000135`（CoreCLR ARM 运行时缺陷）：
   - 出现 → 确认为 ARM Debug 使用了 CoreCLR；确认 csproj 中 Debug|ARM 的 `UseDotNetNativeToolchain=true` 且有 `Default.rd.xml`；重新部署。
4. 调试器附加后应用应停在/进入首屏；至少确认不会在激活阶段崩溃。**不要为了验证让屏幕长时间点亮**（AMOLED 烧屏风险）；确认后尽快结束调试会话或让用户自行查看。
5. 可让用户确认首屏是否符合预期（例如首次启动进入账户设置页）。用户主动给出的观察可以作为证据记录，但注明来源。

**Gate 6 通过标准**：VS2015 ARM 部署成功，调试会话 “正在运行” 且不退出（0xc0000135 不再出现）。

---

## Phase 7 — Device Portal 验证（Gate 7）

**前提**：手机已连 Wi-Fi（或 USB 反向端口），Device Portal 开启。**当前 PIN 必须由用户在手机“配对”界面实时提供**（6 位、区分大小写、每次弹出不同、会过期）；不要复用 `PIN.txt` 里的旧值。

```powershell
# 1) 配对（Wi-Fi，假设手机 IP 192.168.2.6；PIN 用用户刚给的）
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/device-portal.ps1 -Action pair -Phone 192.168.2.6 -Pin <当前PIN>
# 2) 基本信息
... -Action info
# 3) 查找应用
... -Action packages -Filter PocketMail
# 4) 用 Portal 正常启动（非调试器）
... -Action launch -AppId 'PocketMail.Mail_2n7kbm4x0d6ng!App'
# 5) 观察进程是否存活
... -Action watch -Filter PocketMail -Seconds 20
# 6) 崩溃转储
... -Action dumps
# 7) 结束进程
... -Action stop -Package 'PocketMail.Mail_1.0.0.0_arm__2n7kbm4x0d6ng'
```

要点（细节见 `references/device-portal.md`）：

- 配对：先 `GET https://<host>/` 取得 `CSRF-Token` cookie，再 `POST /api/authorize/pair?pin=<pin>&persistent=1` 带 `X-CSRF-Token` 头和空 body（必须 Content-Length 0，否则 411）；成功 200 + `WMID` cookie（持久 5 天）。
- 所有非 GET 请求都要 `X-CSRF-Token`；不带 cookie 会 307 到 `/authenticate.htm`。
- 首次通过 taskmanager 启动可能 2–4 秒即消失（部署后瞬时现象），重试一次；持续存活 >20 秒且 `CrashDumps` 为空才可报告“正常启动后保持存活”。
- 不要调用 `control/restart`、`control/shutdown`。
- 手机端不支持截图/点击 API，Portal 只能做进程级验证；UI 行为验证仍靠 Phase 5 与用户反馈。
- USB 方式的 Portal 在 15254 上配对可能返回 403，优先用 Wi-Fi `https://<phone-ip>`。

**Gate 7 通过标准**：配对成功；`packages` 能看到目标应用；`launch` 后进程存活并记录 PID/工作集；`CrashDumps` 为空；已 `stop` 清理。

---

## Phase 8 — 收尾与报告（Gate 8）

1. 清理：
   - 停止假服务器、停止调试器会话、结束遗留的应用进程（本地和手机）。
   - 移除本地测试账户；如果手机上部署过测试账户，提醒用户或移除（注意 Portal 不能操作 UI）。
   - 不提交 `%TEMP%` 产物、cookie jar、`project.lock.json`、`bin/obj/AppPackages`。
2. 文档：README 写清楚功能、构建方式、VS2015 使用说明、验证过的内容与**未验证的残留风险**（例如：真机未测真实服务商 TLS 登录、文件选择器、硬件返回键、长时后台）。
3. 提交：`git status` 检查仅包含预期文件；提交信息说明改了什么与验证结果。
4. 最终报告模板（中文，简洁）：

```markdown
## 结果
- 功能：<一句话>
- 代码位置：<路径>

## 验证矩阵
| 检查项 | 结果 | 证据 |
|---|---|---|
| 纯协议/逻辑测试 | 通过（N assertions） | `dotnet run ...` 输出 |
| VS2015 Debug\|x86 构建 | 通过 / 仅 APPX0101 | MSBuild 14 输出 |
| VS2015 Debug\|ARM (.NET Native) 构建 | 通过 | MSBuild 14 输出 |
| 本地 x86 真实 UI 流程 | 通过（列出流程） | UIA 步骤记录/截图 |
| 真机部署（VS2015 调试） | 通过 / 未做 | 调试器状态 |
| 真机 Portal 正常启动存活 | 通过（PID，存活秒数，CrashDumps 空） | API 响应 |
| 重启后首屏与清理 | 通过 | 说明 |

## 已知限制 / 未验证
- <逐条列出>

## 环境
- VS2015 14.0.25420.x，MSBuild 14，SDK 10.0.14393.0，UWP 5.1.0
- 测试机：Windows 11 Home（无 Hyper-V → 无模拟器）；真机 Lumia 950 / W10M 15254.603
```

---

## 决策点速查

| 情况 | 决策 |
|---|---|
| Windows Home 无 Hyper-V | 放弃 W10M 模拟器；本地 x86 + 真机 |
| ARM Debug 报 0xc0000135 | 切 .NET Native（`UseDotNetNativeToolchain=true` + `Default.rd.xml`），不要修 CoreCLR |
| VS2015 编译报某个 14393 没有的 API | 查 14393 winrt 头文件，找 14393 可用替代；不要为通过编译而升级 TargetPlatformVersion |
| CLI 构建只报 APPX0101 | 正常；部署走 VS2015 IDE（layout 注册不需要证书） |
| 现代 MSBuild ARM 打包失败 | 正常；ARM 只用 VS2015 构建/部署 |
| Portal 配对 403 | PIN 过期/大小写/弹窗关闭；请用户重新给出当前 PIN；优先 Wi-Fi |
| Portal POST 411 | 加空 body（`--data-binary @empty.bin` / Content-Length 0） |
| 无真机 | 只报告 x86 验证 + ARM 编译通过；明确标注真机未验证 |
| 用户要求不要长时间亮屏 | 只用 Portal 做非交互验证，UI 确认交给用户 |
