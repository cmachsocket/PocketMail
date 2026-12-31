# 故障排查手册（W10M / VS2015 / UWP）

按“现象 → 原因 → 处理”组织。`SKILL.md` 的速查表是这里最高频条目的子集。
标注 ★ 的是在本工作流中真实踩到并修复过的问题。

## A. 构建与工具链

| 现象 | 原因 | 处理 |
|---|---|---|
| ★ VS2015 明明装了但 `vswhere`/PATH 只显示新 VS | VS2015 不注册到新 `vswhere` 默认结果里 | 直接查 `C:\Program Files (x86)\Microsoft Visual Studio 14.0\Common7\IDE\devenv.exe` 与 `...\MSBuild\14.0\Bin\MSBuild.exe` |
| VS2015 编译报 `CS1061 'ContentDialog' does not contain a definition for 'CloseButtonText'` | 该属性在 `IContentDialog2`（14393 之后） | 用 `PrimaryButtonText` / `SecondaryButtonText`；不要写 `DefaultButton` |
| 编译报新 SDK 才有的类型/属性找不到 | 14393 元数据里没有 | 在 `Include\10.0.14393.0\winrt\*.h` 搜成员名；用 14393 支持的最小 API 重写 |
| `'byte[]' does not contain a definition for 'LongLength'` | UWP 5.1.0 的精简 BCL | `(long)data.Length` |
| `'StackPanel'/'Grid' does not contain a definition for 'IsEnabled'` | 非 `Control` 没有此属性 | 逐个给子控件设 `IsEnabled`，或用外层 `Control` 包一层 |
| `'TextBox' does not contain a definition for 'VerticalScrollBarVisibility'` | WPF 属性，UWP 在 ScrollViewer | 附加属性 `ScrollViewer.VerticalScrollBarVisibility="Auto"` |
| 用了 C# 7 语法（`out var`、元组、模式匹配、局部函数、`using var`）报语法错 | `<LangVersion>6</LangVersion>` | 改写为 C# 6（见 `api-compatibility-csharp6.md`） |
| 中文常量/界面文本在应用或测试里乱码、显示 `???` | 源文件没有 UTF-8 BOM，msbuild 按系统代码页（GBK）读入 | 运行 `scripts/ensure-utf8-bom.ps1`；重新加载文件；确认 `.cs/.xaml/.resw/.json/.csproj` 全部带 BOM |
| MakePRI 警告：`Resources found for language(s) 'zh-cn' but no resources found for default language(s): 'en-US'` ★ | 只有 zh-CN resw，缺 en-US | 增加 `Strings\en-US\Resources.resw` 并作为 `PRIResource` |
| 现代 MSBuild 警告 en-us 资源 vs 默认语言 zh-Hans-CN ★ | 默认语言与资源不匹配 | 确保 `zh-CN` 和 `en-US` 两份 resw 都存在且都被包含 |
| VS2015 警告“缺少运行时指令(rd.xml)文件” ★ | 没有把 `Properties\Default.rd.xml` 作为 Content 包含 | csproj 加 `Content Include="Properties\Default.rd.xml"` |
| VS2015 CLI 构建报 `APPX0101` 签名密钥错误 | CLI 构建执行了打包，无证书 | 正常现象：IDE 部署不需要证书；或者配 `PackageCertificateKeyFile` / pfx |
| VS2015 CLI 增量 Build 报 `MakeAppx : error : The mapping file can't be parsed` / `PackageLayout\entrypoint\App.exe` 不存在 ★ | 编译已成功；`obj\...\PackageLayout` 残留状态（VS2015 同时开着解决方案时更易出现） | 加 `-Rebuild` 重跑；不要把它当成编译或代码错误 |
| `APPX4001 AppxBundlePlatforms 未显式设置` | 打包未指定 bundle 平台 | 警告可忽略 |
| VS2015 构建报找不到 `project.lock.json` | VS2015 使用 project.json，需要先还原 | 用 VS2015 打开解决方案触发还原；不要提交 lock 文件但本机要有 |
| 现代 MSBuild 报缺 RID / `RuntimeIdentifier` 相关错 | 双模式 csproj 缺 `RuntimeIdentifiers` 或每平台 RID | 加 `win10;win10-x86;win10-x64;win10-arm;win10-arm64` 与按平台 `RuntimeIdentifier` |
| 现代 MSBuild ARM 打包失败（要求目标 SDK ≤ 22621） | 新打包工具不再支持高 SDK 打 ARM UWP | 正常；ARM 只用 VS2015 构建/部署 |
| 修改 csproj 后 VS2015 打不开/加载失败 | XML 语法或 ItemGroup 条件写错 | 用 XML 解析器校验；恢复上一步可工作版本再小步修改 |
| `.ps1` 脚本含中文在 PowerShell 5.1 报解析/匹配错误 ★ | 脚本不是 UTF-8 BOM | 用 `ensure-utf8-bom.ps1`（包含 `.ps1`） |

## B. 运行时（真机 / ARM）

| 现象 | 原因 | 处理 |
|---|---|---|
| ★ 手机启动应用立即闪退，事件/调试输出 `0xc0000135`（`-1073741515`，STATUS_DLL_NOT_FOUND） | Debug\|ARM 用了 CoreCLR 调试运行时，在 15254 设备上无法加载 | 对 Debug\|ARM 设置 `<UseDotNetNativeToolchain>true</UseDotNetNativeToolchain>`，加 `Default.rd.xml`；重新部署。Release\|ARM 默认也是 .NET Native |
| ★ 首次启动白屏/启动屏很久 | 启动路径上构建了两个页面；同步初始化（代码页注册、读大设置）；.NET Native 冷启动；调试器附加 | 在 `App.OnLaunched` 选对第一页；删除 `OnNavigatedTo` 里的同步重定向；把代码页注册等延后/懒加载；真机正常启动（非调试）更快 |
| ★ 首屏显示错误页面（例如首次启动进到空收件箱而不是设置页） | 在 `MainPage.OnNavigatedTo` 里同步 `Frame.Navigate(AccountPage)` 被重入忽略 | 首屏选择放到 `App.OnLaunched`；兜底重定向用 `Dispatcher.RunAsync` 且只执行一次 |
| 调试器显示“正在运行”但手机停在启动屏很久 | .NET Native 调试附加慢（尤其 Debug\|ARM） | 等 30 秒以上；或结束调试改用 Phase 7 Portal 正常启动验证 |
| 手机上访问网络失败、看不到日志 | 缺 `internetClient` 能力、TLS 版本、服务端拒绝 | 检查 manifest `Capability`；`StreamSocket.UpgradeToSslAsync` 用服务器支持的 TLS；把服务器响应码映射为用户文案 |
| 真机运行时崩溃但无输出 | .NET Native 下部分异常信息被裁剪、无调试器 | 用 VS2015 ARM 调试复现；或看 Device Portal `/api/debug/dump/usermode/dumps`；检查 `Application.UnhandledException` 处理 |
| 应用被挂起后回来状态丢失 | 未在 `OnSuspending` 保存/恢复 | 保存即时草稿/导航状态；页面 `OnNavigatedTo` 重新加载必要数据 |
| 页面返回键不工作/退出应用 | 未处理 `BackRequested` 或未显示返回按钮 | `SystemNavigationManager` 设置 `AppViewBackButtonVisibility=Visible` 并订阅 `BackRequested`，按 `Frame.CanGoBack` 处理 |
| 应用在真机上无法启动调试，部署失败 | 开发者模式/设备发现未开、USB 驱动、IPOverUsbSvc 未运行、上次调试未停 | 检查手机开发者设置；`IpOverUsbSvc` 服务运行；停掉上次调试会话重试 |

## C. VS2015 IDE 与 UIA 自动化

| 现象 | 原因 | 处理 |
|---|---|---|
| UIA 找不到 VS2015 模态对话框 | 模态框是 Win32 `#32770`，不在 UIA 树里 | `EnumWindows` 按 PID 找 `#32770` → `EnumChildWindows` 找按钮文本 → `SendMessage(h, BM_CLICK=0x00F5, 0, 0)` |
| 弹“该文件在此编辑器中具有未保存的更改，并已从外部更改。是否重新加载它?” ★ | 外部脚本改了 VS 打开的文件（BOM 重写/其它保存） | 点 `全是(&A)`；更稳妥是停调试→关文件→改→重载；不要给编辑器 SendKeys |
| 编辑器里多了不该有的换行/字符 ★ | 对 VS 用了 `SendKeys` 输入 | 撤销；改用 UIA 模式或文件写入 + 重载 |
| UIA 报 `ElementNotAvailableException`、“无法识别的错误”、`ElementNotEnabledException` ★ | VS 正在生成/重新加载/停止调试后忙 | 等 3–6 秒重试；循环直到超时 |
| 切换输出窗口来源后内容没变 ★ | 只 `Select` 没提交 | Expand → 找 ListItem → `Select` → `SetFocus` → `SendKeys "{ENTER}"`；然后再读 `WpfTextView` 的 `TextPattern` |
| 找不到“输出”窗口 | 被关闭 | UIA 打开 视图 → 输出 |
| 自动选“解决方案平台=ARM”失败 | 下拉项是虚拟化/折叠的 | `ExpandCollapse.Expand` 后在 VS 主窗口（或 popup）里找 `ListItem` 按 `Name` → `SelectionItemPattern.Select` → `Collapse` |

## D. 本地 x86 UI 测试

| 现象 | 原因 | 处理 |
|---|---|---|
| UIA 点击落点错 / 截图只截到 1707×1067 ★ | PowerShell DPI-unaware，150% 缩放下坐标虚拟化 | 使用前 `SetProcessDPIAware()`；用 `scripts/ui-automation-helpers.ps1` 的初始化 |
| `ListView` 行点击后没进详情页 ★ | `ItemClickEnabled` 列表需要真实指针点击而非 `SelectionItemPattern` | `SetForegroundWindow` 后用 UIA 边界的物理坐标 `SetCursorPos` + `mouse_event`；首击可能只激活窗口，重试 |
| UWP 窗口按进程名找不到 ★ | 窗口属于 `ApplicationFrameHost`，应用是子窗口 | 按顶层 `ApplicationFrameWindow` 的 `Name`（= DisplayName，例如“轻邮”）找，或在其中找 `CoreWindow` 子元素 |
| 中文控件名/文本找不到 | 脚本没有 BOM，中文字面量被读成乱码 | `.ps1` 存 UTF-8 BOM |
| 登录/连接测试服务器失败 | 假服务器没起、端口不对、选了 TLS 而假服务器是明文 | 先确认 `--serve` 进程存活；账号选择“无加密”；端口 14300/25250 与启动参数一致 |
| 修改代码后测试的是旧界面 | 调试实例未重部署、旧应用仍在运行 | 停止调试 → 重新 F5；确认输出窗口显示部署与启动成功 |
| 测试后残留账户导致首屏不对 ★ | 没通过 UI 移除测试账户或删了 `settings.dat` 但 Credential 还在 | 用 UI“移除账户”清理；测试脚本末尾固定加清理步骤 |
| 搜索 `settings.dat` 还能看到旧邮箱字符串 ★ | ESE 数据库不擦除已删除内容 | 通过读取设置/UI 状态判断是否已移除，不要 grep `settings.dat` |

## E. Device Portal

| 现象 | 原因 | 处理 |
|---|---|---|
| 配对 403 ★ | PIN 过期、大小写错误、用了旧 PIN（历史记录里的旧值） | 请用户从手机当前 Pair 界面给新 PIN，立即 POST；每次 Pair 都会变 |
| 配对 411 | POST 无 body/Content-Length | `curl --data-binary "@empty.bin"`（先建 0 字节文件） |
| API 返回 307 到 `/authenticate.htm` | 未带/过期的 WMID cookie | 重新配对；确认每条请求 `-b <jar>` |
| 非 GET 返回 403/CSRF 错误 | 缺少/错误的 `X-CSRF-Token` | `GET /` 刷新 cookie，读取 jar 中 `CSRF-Token` 值放入头 |
| USB 10080/10443 端口可访问但配对 403 ★ | 15254 USB Portal 配对限制 | 用 Wi-Fi `https://<phone-ip>`（实测成功） |
| taskmanager 启动后进程 2–4 秒消失 ★ | 部署后首次启动瞬时现象 | 重试一次并轮询；看 CrashDumps；仍消失则查部署/调试日志 |
| 某端点 404（`/api/wer/reports` 等）★ | Mobile 15254 不支持 | 不依赖这些端点；用 `debug/dump/usermode/dumps` + 进程列表 |
| 只能确认进程，看不到界面 | Portal 无截图/触控 API（15254） | 界面流程用本地 x86 UIA 验证；真机交由用户目视确认或 VS 调试 |
| 手机长时间亮屏发热 | 用户担心 AMOLED 烧屏 ★ | 不要长亮屏幕；配对后靠 Wi-Fi + Portal 验证，熄屏可能断连时短时点亮即可 |

## F. 其它

- **Windows Home 运行模拟器**：不可行（无 Hyper-V Platform）。不要反复尝试下载 EmulatorSetup.exe 或折腾 Hyper-V 脚本；直接说明限制并采用 x86 + 真机。
- **把“能编译”当“能用”**：必须走 Phase 5/7；未做的验证在报告里明确列为未验证。
- **把新 SDK 编译通过当成 14393 兼容**：永远以 VS2015 构建 + 14393 头文件核对为准。

## G. 多账户 / OAuth / 本地部署实测补充（PocketMail 多账户阶段）

| 现象 | 原因 | 处理 |
|---|---|---|
| VS2015 编译报 `System.Security.Cryptography` 不存在 / 找不到 `RandomNumberGenerator` 等 | UWP 5.1.0 默认引用的 .NET 表面较小，不能照搬桌面 .NET 的加密 API | 不引入该命名空间：需要 SHA-256 时写纯托管实现（按 FIPS 180-4，已用 RFC 7636 向量验证）；需要随机字节时用 `Guid.NewGuid().ToByteArray()` 等替代并说明强度取舍，或显式添加对应 NuGet 包 |
| 代码用 `WebAuthenticationResult.ErrorDetail` 报 CS1061 | 14393 的 `WebAuthenticationResult` 只有 `ResponseStatus` / `ResponseData` / `ResponseError` 等成员，没有 `ErrorDetail` | 只用 14393 已有成员；失败提示用 `ResponseStatus` |
| 新增 `.cs` 文件后 VS2015 报找不到类型/命名空间（文件明明存在） | 旧式 csproj 必须显式列出 `<Compile Include="..." />`；桌面测试工程也只链接了旧文件 | 新文件同时加入 `PocketMail.csproj` 的 `Compile` 项和 `tests\ProtocolTests\ProtocolTests.csproj` 的 `Compile` 链接 |
| 用旧式 `project.json` 的工程在桌面测试项目里引用新源码后编译失败 | 测试工程是 SDK 风格但显式 `Compile Include` 列表，不会自动包含新文件 | 每个新增的纯 C# service（如 `MailHub.cs`、`AggregateInbox.cs`）都要加到测试 csproj |
| 不经 VS 调试直接启动本地 x86 注册包后登录报“无法连接到 127.0.0.1:端口” | 正常启动的 UWP 默认无回环豁免（VS 调试会话会自动加） | `cmd /c "CheckNetIsolation.exe LoopbackExempt -a -n=<小写包族名>"`（例 `pocketmail.mail_xxx`，经 cmd 调用且用小写），测试后 `-d` 移除 |
| 本地运行起来还是旧代码/旧布局 | `Add-AppxPackage` 仍指向旧的 `bin\...\AppX` 注册；或 `dotnet run --no-build` 用了旧二进制 | 先停进程、`Remove-AppxPackage`，再 `Add-AppxPackage -Register <bin\x86\Debug\AppxManifest.xml>`；测试工程先 `dotnet build -c Release` 再直接运行 exe |
| 手机偶尔首屏卡死，Portal 看不出原因 | 启动路径在首帧前同步访问 `PasswordVault` / `LocalSettings`，或 UI 线程同步 `_gate.Wait()`；Portal 只能看进程存活/崩溃转储 | 首屏只做 `LocalSettings` 轻量判断并先渲染；`PasswordVault` 读写移到 `Task.Run`（COM 单元异常回退 UI 线程）；用户可见延迟放到 `OnNavigatedTo` 的 `await Task.Delay(40)` 之后；用 `LogoutAsync`（`WaitAsync`）替换同步 `Wait()`；给初始化加 generation 计数与错误+重试状态 |
| 刷新列表后标题/开关仍按旧的“聚合/单账户”模式工作 | 重置状态后只填了列表，没同步设置 `_isAggregate` / `_selectedFolder` / `_folderTitle` 等字段 | 用统一的 `SetSelectionState(aggregate, account, folder)` 同时设置字段并触发属性通知，所有分支（默认、恢复、切换）都走它 |
| 多账户/聚合/垃圾邮件开关 UI 自动化点击无效 | 折叠侧栏中的元素仍在 UIA 树里但 `IsOffscreen=true`、坐标无效；`Get-Texts` 不含 Edit 文本 | 先确认侧栏已展开再操作（检查控件 `IsOffscreen`）；文本框/下拉框用 `Get-TextById` / 值模式读取，不要只靠可见文本列表 |
| OAuth 协议逻辑难以真机/真实服务测试 | 没有 Azure 应用与真实账号时无法走浏览器授权 | 把 `OAuthClient` 设计为可注入 `HttpMessageHandler`，用假处理器验证授权码交换/刷新/错误映射；把 `OAuth2` 纯函数（PKCE、URL、重定向解析、XOAUTH2 串）单独测；IMAP/SMTP 假服务器加 XOAUTH2（SASL-IR 与两步式）覆盖认证路径 |
