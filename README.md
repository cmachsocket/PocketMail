# 轻邮 PocketMail

一个用 **Visual Studio 2015** 开发的 Windows Phone / Windows 10 UWP 邮箱客户端（C# + XAML，单账户）。

- **项目位置**：`C:\Users\cmach_socket\source\repos\PocketMail`
- **解决方案**：`PocketMail.sln`（VS2015，Format Version 12.00）
- **目标平台**：Windows 10 Mobile / Windows 10（UAP，最低 10.0.10586，VS2015 目标 SDK 10.0.14393）
- **依赖**：`Microsoft.NETCore.UniversalWindowsPlatform 5.1.0`、`System.Text.Encoding.CodePages 4.0.0`
- **语言版本**：C# 6（`<LangVersion>6</LangVersion>`，与 VS2015 自带编译器一致）

## 功能

- 邮箱账户配置与登录验证：邮箱地址、发件人名称、密码/授权码；内置 QQ、163、126、yeah.net、139、新浪、阿里、Outlook/Hotmail、Gmail、iCloud、Yahoo 等常用服务商预设，支持自动识别域名与完全手动配置（IMAP / SMTP 主机、端口、SSL/TLS、STARTTLS、不加密、登录用户名）。
- 密码使用系统 `PasswordVault` 保存，其余设置保存在 `ApplicationData.LocalSettings`。
- 文件夹列表（SplitView 侧栏）：自动识别收件箱、已发送、草稿箱、已删除、垃圾邮件、归档（优先使用 `\Sent` 等 special-use 属性，其次按常见中英文名称匹配），支持中文/自定义文件夹（IMAP 修改版 UTF-7）。
- 邮件列表：每页 25 封、由新到旧、加载更多、刷新、未读加粗/未读色条、星标、发件人首字头像、相对日期。
- 邮件详情：拉取完整 MIME 内容，自动解析纯文本 / HTML / `multipart/alternative` / `multipart/related` / `multipart/mixed` / `multipart/signed`，GBK/GB2312/GB18030/Big5 等编码，RFC 2047 编码头、RFC 2231 参数、base64 / quoted-printable；`cid:` 内嵌图片自动转成 `data:` 直接显示；HTML 经脚本/事件属性清理后交给 WebView 渲染。
- 附件：详情页点击附件通过 `FileSavePicker` 保存；写信页通过 `FileOpenPicker` 多选添加（单个 ≤ 20 MB、总计 ≤ 25 MB、最多 10 个）。
- 写邮件 / 回复 / 全部回复 / 转发：自动填写收件人、主题前缀（`Re:` / `Fwd:`，不重复添加）、引用正文、`In-Reply-To` / `References`，转发保留附件。
- 发送：SMTP（AUTH LOGIN / PLAIN、SSL/TLS、STARTTLS），发送成功后在后台把副本 `APPEND` 到「已发送」；发送后提示副本保存结果。
- 草稿：保存到「草稿箱」（带 `\Draft` 标记并保留密送头）。
- 删除：移动到「已删除」（优先 `MOVE`，否则 `COPY + \Deleted + EXPUNGE`），在「已删除」中永久删除（`UID EXPUNGE` / `EXPUNGE`）。
- 已读/未读、星标切换；在列表与详情之间同步状态。
- 网络异常、超时、认证失败、协议错误均映射为中文提示；读操作在连接被服务器断开后自动重连并重试一次。

## 目录结构

```
PocketMail/
├─ PocketMail.sln                VS2015 解决方案
├─ README.md
├─ .gitignore
├─ .opencode/skills/w10m-uwp-dev/  W10M UWP 开发 AI Skill 与标准工作流（本仓库核心产出，详见下文）
├─ PocketMail/                   UWP 应用项目
│  ├─ PocketMail.csproj          双模式工程文件（VS2015 用 project.json；新版 MSBuild 用 PackageReference）
│  ├─ project.json               VS2015 / NuGet 3.x 依赖与运行时（含 ARM/AOT）
│  ├─ Package.appxmanifest       应用清单（internetClient 能力、手机身份、磁贴与启动画面）
│  ├─ Properties/Default.rd.xml  .NET Native 运行时指令（ARM Debug / 全部 Release 使用）
│  ├─ App.xaml(.cs)              应用入口、全局样式、MailSession 单例；按是否已配置账户选择首屏
│  ├─ MainPage.xaml(.cs)         邮件列表 + 文件夹侧栏
│  ├─ MessagePage.xaml(.cs)      邮件详情
│  ├─ ComposePage.xaml(.cs)      写邮件 / 回复 / 转发
│  ├─ AccountPage.xaml(.cs)      账户设置
│  ├─ Assets/                    磁贴、应用商店与启动画面 PNG
│  ├─ Strings/zh-CN|en-US/Resources.resw  中英文资源字符串（同时保证 PRI 生成无警告）
│  ├─ Common/                    ObservableObject、错误提示映射、格式化工具
│  ├─ Models/                    MailAccount、MailFolder、UI 绑定模型
│  ├─ ViewModels/                MainViewModel
│  ├─ Services/
│  │  ├─ SocketTransport.cs      UWP StreamSocket 传输（TLS 1.2 / STARTTLS）
│  │  ├─ MailSession.cs          会话层：登录、分页、标记、删除、发送、草稿、自动重连
│  │  ├─ ServerPresets.cs        服务商预设
│  │  └─ AccountStore.cs         LocalSettings + PasswordVault 持久化
│  └─ Protocol/                  纯 C# 协议层（不依赖 UWP，可单独测试）
│     ├─ IMailTransport.cs / BufferedTransport.cs   流抽象、超时、按行/字面量读取
│     ├─ ImapClient.cs / ImapModels.cs / ImapUtf7.cs  IMAP4rev1（UIDPLUS、MOVE、ID、STARTTLS）
│     ├─ SmtpClient.cs             SMTP 提交（AUTH LOGIN/PLAIN、STARTTLS、点填充）
│     ├─ MimeParser.cs / MimeHeaders.cs / MimeModels.cs  MIME 解析
│     ├─ MimeBuilder.cs / ComposeFactory.cs              组信与回复/转发草稿
│     └─ TextUtil.cs / MailExceptions.cs                 编码、RFC 2047/2231、HTML、日期、异常
└─ tests/ProtocolTests/          桌面端验证用控制台测试（net10.0，不参与 VS2015 解决方案）
   ├─ Program.cs                  417 项断言
   ├─ FakeImapServer.cs / FakeSmtpServer.cs  本地回环的假 IMAP / SMTP 服务器（测试与 `--serve` 界面联调共用）
   ├─ TcpTransport.cs (TestSupport.cs)       TcpClient + SslStream 传输实现
   └─ ProtocolTests.csproj         以链接方式编译 PocketMail/Protocol 等源码
```

## 用 Visual Studio 2015 打开与运行

1. 安装 **Visual Studio 2015 Update 3**，勾选「通用 Windows 平台开发工具」以及 **Windows 10 SDK 10.0.14393**（项目目标版本）。建议同时安装 NuGet 3.5 或更高版本（VS2015 Update 3 自带）。
2. 双击 `PocketMail.sln`。首次打开时 VS2015 会根据 `project.json` 还原 NuGet 包并生成 `project.lock.json`（需要联网；如果还原失败，检查「工具 → NuGet 包管理器 → 程序包管理器设置」中的包源）。
3. 选择配置后按 F5 或「生成 → 部署解决方案」：
   - `Debug` + `x86` / `x64`：目标选「本地计算机」，可直接在电脑上以窗口方式运行和调试（最快的界面调试方式）；
   - `Debug` + `ARM` / `Release` + `ARM`：目标选「设备」（已连接的 Windows 10 Mobile 手机）。
4. 真机部署需在手机「设置 → 更新和安全 → 开发人员模式」中开启开发人员模式，并确保手机与电脑已通过 USB 连接。
5. 发布到商店前，请按自己的证书修改 `Package.appxmanifest` 中的 `Identity`（`Publisher`、`Name`、`PhoneProductId`）并配置签名。

**首次启动与首屏：**

- 未保存账户时，`App.OnLaunched` 直接导航到「账户设置」页（不再先创建 `MainPage` 再重定向），保存并验证成功后才创建收件箱页；已保存账户时直接进入收件箱并异步加载邮件。这样首帧只需要构建一个页面，明显缩短启动/首屏时间。
- `MainPage` 中仍保留了"账户不存在则跳转账户页"的兜底逻辑，并且延迟到下一个 UI 周期再导航（在 `OnNavigatedTo` 内同步调用 `Frame.Navigate` 会被 Frame 忽略）。

**关于 ARM 调试（重要）：**

- `Debug|ARM` 与 `Release|ARM` 都启用了 .NET Native 工具链（`<UseDotNetNativeToolchain>true</UseDotNetNativeToolchain>`）。原因：在测试用的 Lumia 950（Windows 10 Mobile）上，使用 CoreCLR 调试运行时（`UseDotNetNativeToolchain=false`）部署 Debug 包时，应用一启动就以 `0xc0000135 (STATUS_DLL_NOT_FOUND)` 退出；而同一个工程切换到 .NET Native（ARM）后即可正常启动运行。`x86` / `x64` 的 Debug 配置仍使用 CoreCLR，便于本机快速调试。
- ARM 的 .NET Native 首次生成/切换代码后重新生成需要 1–2 分钟；断点、局部变量等调试功能照常可用，但不支持"编辑并继续"。
- 如果以后 CoreCLR 调试运行时在你的手机上工作正常，可以在项目属性 → 生成 中取消勾选「使用 .NET Native 工具链编译」来切回（或者把 csproj 中 `Debug|ARM` 的 `UseDotNetNativeToolchain` 改回 `false`）。

> 本机没有安装 Windows 10 Mobile 模拟器镜像，且 Windows 11 家庭版不提供 Hyper-V 平台（`vmms`），因此开发调试使用「本地计算机 x86 目标 + USB 连接的 Lumia 950 真机」组合；见下文"构建验证与兼容性"。

## 账户登录说明（重要）

- 本应用通过 **IMAP + SMTP** 使用「邮箱地址 + 密码/授权码」登录，**没有实现 OAuth 2.0 网页授权**。
- **QQ 邮箱、网易 163/126/yeah.net 邮箱**：必须先在网页版设置中开启 IMAP/SMTP 服务，生成**授权码**，在密码框中填写授权码（不是登录密码）。
- **139、新浪、阿里邮箱**：通常需在网页版开启 IMAP/SMTP 服务后使用登录密码或专用密码/授权码。
- **Gmail、Outlook/Hotmail、iCloud、Yahoo**：部分账户已停用或限制基础密码认证，通常需要应用专用密码，或只能使用 OAuth。若提示登录失败，请改用仍支持授权码登录的邮箱。应用内账户页对每个服务商都有对应的提示文字。
- 登录用户名默认等于邮箱地址；少数企业邮箱需要单独填写用户名，可在「手动配置服务器」中修改。
- 用户名/密码、文件夹名中的非 ASCII 字符支持有限：IMAP `LOGIN` 使用 ASCII 引号字符串，中文密码/非 ASCII 用户名可能无法登录；SMTP 地址要求为 ASCII（不支持 SMTPUTF8）。

### 内置服务商预设

| 服务商 | IMAP | SMTP |
| --- | --- | --- |
| QQ 邮箱（qq.com / foxmail.com） | imap.qq.com:993 SSL/TLS | smtp.qq.com:465 SSL/TLS |
| 网易 163 / 126 / yeah.net | imap.163.com / imap.126.com / imap.yeah.net :993 SSL/TLS | smtp.163.com / smtp.126.com / smtp.yeah.net :465 SSL/TLS |
| 139 邮箱 | imap.139.com:993 SSL/TLS | smtp.139.com:465 SSL/TLS |
| 新浪邮箱 | imap.sina.com:993 SSL/TLS | smtp.sina.com:465 SSL/TLS |
| 阿里邮箱 | imap.aliyun.com:993 SSL/TLS | smtp.aliyun.com:465 SSL/TLS |
| Outlook / Hotmail | imap-mail.outlook.com:993 SSL/TLS | smtp-mail.outlook.com:587 STARTTLS |
| Gmail | imap.gmail.com:993 SSL/TLS | smtp.gmail.com:587 STARTTLS |
| iCloud | imap.mail.me.com:993 SSL/TLS | smtp.mail.me.com:587 STARTTLS |
| Yahoo | imap.mail.yahoo.com:993 SSL/TLS | smtp.mail.yahoo.com:465 SSL/TLS |

其他域名在「自动识别」下按 `imap.<域名>:993` / `smtp.<域名>:465` 猜测，可在「手动配置服务器」中覆盖。

## 协议层与测试

`PocketMail/Protocol/` 与 `Services/MailSession.cs` 不引用任何 `Windows.*` API，因此可以在桌面 .NET 上直接验证。`tests/ProtocolTests` 用 `TcpClient` + `SslStream` 实现同一 `IMailTransport` 接口，并内置了支持 IMAP / SMTP 的本地假服务器（明文、STARTTLS、隐式 TLS 三种模式），端到端覆盖：

- 修改版 UTF-7 编解码（包含 RFC 3501 示例）；
- RFC 2047 编码头（UTF-8 / GBK / Q / B）、原始 GBK / UTF-8 头、日期格式、HTML 实体与清理、地址解析；
- MIME：单部分、`multipart/alternative` + `related` + `cid:` 内嵌图、混合附件、RFC 2231 / 续行 / 原始 GBK 文件名、`multipart/signed`、嵌套 `message/rfc822`、LF 换行、未闭合边界、坏 base64、折行主题等；
- 组信后重新解析的往返校验（7-bit 安全、长中文主题、中文主题/附件名、二进制附件、Bcc 处理）；
- 回复 / 全部回复 / 转发的收件人、主题前缀、引用、附件与 `References`；
- SMTP：AUTH LOGIN / PLAIN、错误密码、无 AUTH、拒绝收件人、DATA 点填充与还原、554 拒绝、STARTTLS、隐式 TLS、连接失败；
- IMAP：CAPABILITY、LOGIN 失败、LIST（含中文文件夹、`\Noselect`）、SELECT / EXAMINE、FETCH 头部摘要（字面量解析、FLAGS、INTERNALDATE、日期回退）、UID FETCH 全文、STORE、MOVE、`COPY + EXPUNGE` 回退路径、UID EXPUNGE、APPEND、ID（网易要求）、STARTTLS、隐式 TLS、LOGOUT；
- `MailSession` 端到端：登录、文件夹映射与排序、60 封邮件分页（25/25/10）、全文、已读/星标、删除到已删除及永久删除、带密送与两个附件的发送及 SMTP 字节校验、已发送副本、失败不落副本、草稿、断线后读操作自动重连、STARTTLS 模式下的完整收发。

运行方式（需要 .NET 10 SDK，仅用于测试，与 VS2015 无关）：

```powershell
cd C:\Users\cmach_socket\source\repos\PocketMail
dotnet run --project tests\ProtocolTests\ProtocolTests.csproj -c Release
# 可传入名称子串只跑某一组： dotnet run --project tests\ProtocolTests -c Release -- ImapClient
```

当前结果：**417 项检查全部通过**（`TOTAL: 417 passed, 0 failed`）。

**配合假服务器在本机联调真实 UWP 界面：**

```powershell
# 在后台启动假 IMAP（14300）与假 SMTP（25250），预置 5 封收件箱邮件及已发送/草稿示例
tests\ProtocolTests\bin\Release\net10.0\ProtocolTests.exe --serve 14300 25250
```

然后在 VS2015 里用 `Debug|x86` 在「本地计算机」运行应用（需保持 VS 调试，UWP 调试会话才有回环访问权限），在账户页填写：
邮箱 `user@example.com`、密码 `password123`、勾选「手动配置服务器」、IMAP `127.0.0.1:14300`（不加密）、SMTP `127.0.0.1:25250`（不加密），即可体验登录、收件箱、读信、回复、发送、已发送副本等完整流程；测试完成后在账户页「移除已保存的账户」即可清除本机保存的测试账户。

## 构建验证与兼容性

- **VS2015 实际构建与部署已验证**（本机安装了 Visual Studio 2015 Update 3 / MSBuild 14.0 / Windows 10 SDK 14393）：
  - MSBuild 14 构建 `Debug|x86`、`Debug|ARM`（.NET Native）、`Release|ARM`（.NET Native）均编译成功；命令行直接打包时仅因未配置签名证书而停在 APPX0101（IDE 部署使用布局注册，不需要签名）。
  - VS2015 IDE 将 `Debug|x86` 部署到「本地计算机」运行；将 `Debug|ARM` 部署到 USB 连接的 Lumia 950（Windows 10 Mobile）运行，调试器保持"正在运行"且不再出现 `0xc0000135`。此前 `Release|ARM`（.NET Native）也已在真机上确认可以进入首屏。
  - **真机普通方式启动验证（Lumia 950，Windows 10 Mobile 15254.603 ARM）**：通过手机 Device Portal 的 `POST /api/taskmanager/app` 不带调试器启动已安装的「轻邮」，`/api/resourcemanager/processes` 观察到 `PocketMail.exe` 持续运行 20 秒以上（工作集约 44.5 MB、私有工作集约 7.4 MB、CPU 0%），`/api/debug/dump/usermode/dumps` 返回 `{"CrashDumps": []}`，随后用 `DELETE /api/taskmanager/app` 正常结束进程。说明 ARM 的 .NET Native 包可以在该机（15254.603）上脱离调试器独立启动并稳定驻留。
  - **真实 UI 流程走查（本地 x86 + 假服务器，全程截图核对）**：
    - 首次启动直接显示「账户设置」；输入 `someone@163.com` 自动填入 `imap.163.com:993` / `smtp.163.com:465`；切换到「QQ 邮箱」预设自动变为 `imap.qq.com:993` / `smtp.qq.com:465`；再改为手动配置 `127.0.0.1:14300` / `25250`（不加密）→ 登录并保存；
    - 收件箱显示 5 封邮件（未读加粗 / 未读色条 / 星标 / 已读变淡 / 发件人首字头像 / 日期）；侧栏可切换「已发送」「草稿箱」「已删除」等文件夹；
    - 打开邮件详情（主题、发件人、收件人、日期、WebView 正文、底部操作栏），未读邮件阅读后自动变已读；点击星标取消后返回列表，该行星标与未读色条同步消失；
    - 「回复」→ 写信页自动填好收件人、`Re:` 主题和带署名行的引用原文 → 发送 →「发送成功」对话框（已发送副本保存成功）→「已发送」中出现该回复；
    - 从列表「写邮件」新建邮件并发送 → 出现在「已发送」；「存草稿」→ 对话框提示 → 出现在「草稿箱」；
    - 删除邮件 → 确认框提示将移到「已删除」→ 列表行消失 →「已删除」中出现该邮件 → 在「已删除」再次删除 → 确认框提示将永久删除 → 该文件夹变为空状态；
    - 输入错误密码 → 页面顶部显示中文错误提示（`登录失败：…[AUTHENTICATIONFAILED] Invalid credentials…` 及授权码注意事项）；
    - 「账户设置 → 移除已保存的账户」→ 确认后表单清空；重启应用仍直接进入全新的「账户设置」首屏（本机测试账户数据已清除）。
- 新版 MSBuild（VS2026 / MSBuild 18）仍可构建本工程：`Debug|x86`、`Debug|x64` 编译、清单校验、PRI 生成与 `.appx` 打包全部成功（0 警告 0 错误）。`Debug|ARM` 在 MSBuild 18 上只差最后打包一步（新版打包工具要求目标 SDK ≤ 22621 才能打 ARM 包），代码与 XAML 编译正常。
- **VS2015 / SDK 14393 API 兼容性**：`ContentDialog.CloseButtonText` 与 `ContentDialog.DefaultButton` 属于后续 SDK 才加入的 `IContentDialog2`，Windows 10 SDK 14393 的元数据中并不存在（VS2015 编译会报 CS1061）。应用内所有对话框已改用 14393 就已提供的 `PrimaryButtonText` / `SecondaryButtonText`。在 VS2015 的 `Debug|ARM` 实际编译反馈中，除 4 处 `CloseButtonText` 外没有其它 C# 或 XAML 错误，该问题已修复。
- **Windows 10 Mobile 可用性注意点**：
  - ARM 的 Debug/Release 都走 .NET Native（原因见上文）；CoreCLR 调试运行时在本测试机上会以 `0xc0000135` 退出；
  - 首屏按账户状态直接路由（未配置账户 → 账户设置页），不再构建两个页面；
  - `ContentDialog` 只使用 14393 已有的按钮属性（`PrimaryButtonText` / `SecondaryButtonText`），在无 `CloseButtonText` 的运行时上显示正常（已在 14393 目标上验证）；
  - `Properties/Default.rd.xml` 已加入工程（.NET Native 运行时指令，模板默认值）；
  - 代码页（GBK / GB18030 / Big5 等）的注册延迟到首次文本解码（`TextUtil` 静态构造函数）时才执行，App 构造与首屏不承担这部分初始化开销；
  - 手机端真机调试运行正常，但受限于没有手机屏幕的远程可视化，**未在真机上完成整套"填写账户 → 收发信"操作**；协议与界面流程是在本地 x86 目标上完整验证的。
- 同一份 `PocketMail.csproj` 的兼容方式：
  - **VS2015（VisualStudioVersion = 14.0）**：目标 SDK 取 `10.0.14393.0`，忽略 `PackageReference`，由 `project.json` 还原包；
  - **新版 MSBuild**：目标 SDK 取 `10.0.26100.0`，由带条件的 `PackageReference` 还原同样的包。
  - `Strings/zh-CN` 与 `Strings/en-US` 资源同时存在，VS2015 与新版 MSBuild 的 MakePRI 均无语言相关警告。
- **关于模拟器**：本机未安装 Windows 10 Mobile 模拟器镜像，且操作系统为 Windows 11 家庭版、没有完整的 Hyper-V 平台，Microsoft Emulator for Windows 10 Mobile 无法在本机运行；因此使用「本地计算机 x86 目标 + Lumia 950 真机」代替。若在装有 VS2015 模拟器组件的 Windows 专业版/企业版上开发，可直接把目标从「设备」切换为对应的手机模拟器部署，无需改代码。
- 所有源码均保存为 **UTF-8 with BOM**，避免中文 Windows 下 VS2015 误按 GBK 读取中文字符串。

## AI 开发 Skill 与工作流（w10m-uwp-dev）

本仓库最重要的产出物是面向「用 VS2015 开发 Windows 10 Mobile / w10m UWP 应用」的可复用 AI 规范；PocketMail 只是它的验证载体。

- **Skill 入口**：`.opencode/skills/w10m-uwp-dev/SKILL.md`（OpenCode 项目级 skill，本仓库内自动发现；同时已安装到全局 `C:\Users\cmach_socket\.config\opencode\skills\w10m-uwp-dev`，任意会话可用）。
- **标准工作流**：`references/workflow.md`，Phase 0–8 每阶段带通过门（Gate）与证据要求：
  0. 环境探测 → 1. 工程骨架 → 2. 实现（C# 6 / SDK 14393 约束）→ 3. 纯逻辑测试 + 假服务器 → 4. VS2015 构建门（x86 + ARM .NET Native）→ 5. 本地 x86 真实 UI 自动化验证 → 6. 真机部署门 → 7. Device Portal 启动/进程/崩溃验证 → 8. 清理与报告。
- **参考文档**（`references/`）：
  - `workflow.md`：完整阶段、命令、判定点、报告模板；
  - `environment-and-build.md`：VS2015 / MSBuild 14 / SDK 14393 探测、双模式 csproj + project.json、构建结果解读、VS2015 IDE 自动化部署要点、Home 版无完整 Hyper-V 模拟器的事实；
  - `api-compatibility-csharp6.md`：C# 6 限制、14393 与 UWP 5.1.0 实测 API 差异（如 `ContentDialog` 无 `CloseButtonText`）、XAML/x:Bind、存储与生命周期；
  - `device-portal.md`：手机 Device Portal 配对（当前 PIN + CSRF/WMID cookie）与已验证 REST 端点（`os/info`、`packagemanager/packages`、`resourcemanager/processes`、`taskmanager/app`、`debug/dump/usermode/dumps` 等）；
  - `local-ui-testing.md`：本地 x86 + 假服务器 + DPI 感知 UIA 自测方法；
  - `pitfalls.md`：按类别整理的故障排查表；
  - `verification-checklist.md`：完成定义（DoD）、证据矩阵与报告要求。
- **脚本与模板**（`scripts/`、`templates/`）：
  - `probe-environment.ps1`（环境体检）、`ensure-utf8-bom.ps1`（BOM 检查/修复）、`build-vs2015.ps1`（MSBuild 14/现代 MSBuild 包装，区分 APPX0101 与真实错误）、`device-portal.ps1`（pair/info/packages/processes/launch/watch/stop/dumps）、`ui-automation-helpers.ps1`（DPI 感知 UIA 辅助函数）；
  - `UwpApp.csproj.template`、`project.json`、`Package.appxmanifest.template`、`Default.rd.xml`、`Resources.resw.template`、`app-first-page-routing.cs.txt`、`App.sln.template`。
- **单元测试**（`tests/Invoke-SkillTests.ps1`）：自包含测试运行器，不依赖 Pester、网络、手机或 VS2015（宿主机相关的断言自动适配），共 15 个测试 / 80+ 断言，覆盖：
  - `ensure-utf8-bom.ps1`：补 BOM、`-Check` 退出码与不改文件、`-Quiet`、忽略 `.md`、排除 `bin/`/`obj/`、跳过 UTF-16；
  - `probe-environment.ps1`：退出码与报告结构（VS2015 存在时要求 PASS）；
  - `build-vs2015.ps1`：参数错误路径、MsBuild 参数组合（`-Rebuild`/`-Modern`）、`Get-BuildDiagnostics` 对 CS 错误、`MakeAppx : error :`、`APPX0101`、`APPX4001` 的分类；
  - `device-portal.ps1`：Netscape cookie jar 解析（含 `#HttpOnly_`）、`Get-CookieValue`、Base64 + URL 转义、CLI 参数校验（无网络请求）；
  - `ui-automation-helpers.ps1`：加载、函数/原生类型齐全、无对话框时不抛异常；
  - Skill 完整性：`SKILL.md` frontmatter 与引用路径存在、全部 `.ps1` 带 BOM、模板替换 token 后 XML/JSON 合法、csproj 模板 `Debug|ARM` 使用 .NET Native、`Debug|x86` 不使用、模板不含本次会话的真实 PIN/IP/cookie 文件名。
  - 运行方式（Windows PowerShell 5.1）：`powershell -NoProfile -ExecutionPolicy Bypass -File .opencode\skills\w10m-uwp-dev\tests\Invoke-SkillTests.ps1`（加 `-Filter portal` 等可只跑子集）；本机结果：**15 passed, 0 failed, 0 skipped**。
  - GitHub Actions：`.github/workflows/skill-tests.yml` 在 `windows-latest` 上每次 push / PR 运行同一套 skill 单元测试，并运行 `tests/ProtocolTests` 协议测试（417 项断言）。
- **使用方式**：新开 w10m / VS2015 UWP 任务时直接说需求即可触发该 skill（或让 AI “读取 w10m-uwp-dev skill”）；第一步运行 `scripts/probe-environment.ps1`，之后严格按 `references/workflow.md` 的阶段门推进。
- **本仓库内的脚本验证记录**（Windows PowerShell 5.1 实跑）：`probe-environment.ps1` 语法解析通过、运行 0 FAIL；`build-vs2015.ps1` 用 VS2015 构建 `Debug|x86`（`-Rebuild`，仅剩预期的 APPX0101 签名错误）与 `Debug|ARM`（.NET Native，仅 APPX0101），并用现代 MSBuild 18 构建 `Debug|x86`（0 警告 0 错误）；`ensure-utf8-bom.ps1 -Check` 通过；`ui-automation-helpers.ps1` 可正常加载；`device-portal.ps1` 在手机当前不可达时返回明确错误与退出码 1。另外记录了 CLI 增量构建遗留 `MakeAppx` 映射错误时用 `-Rebuild` 复现稳定结果的注意事项。

## 已知限制

- 单账户；没有多账户切换。
- 未实现 OAuth 2.0（见上文）；未实现 Gmail 的 XOAUTH2。
- 没有后台任务/推送/IDLE：新邮件需要进入应用后手动刷新（或重新打开文件夹）获取。
- 不支持解密 S/MIME、PGP 加密邮件（`multipart/encrypted` 会提示暂不支持）；`multipart/signed` 仅读取被签名的第一部分，不做签名验证。
- 不支持在服务器端更新已有草稿（每次保存都会追加一条新草稿）。
- 大附件会整体载入内存；发送/保存超大附件可能受手机内存限制。
- HTML 超过约 150 万字符时退回纯文本显示（`WebView.NavigateToString` 有大小限制）。
- 真机上已验证 ARM 构建（.NET Native）通过调试器和 Device Portal 普通方式都能启动并稳定运行；但受限于无法远程操作手机屏幕，尚未在真机上实际填写服务商授权码完成登录/收发，附件选择/保存（`FileOpenPicker` / `FileSavePicker`）、系统返回键、真实服务商的 SSL/TLS 登录等也未逐项点测。`Debug|ARM` 首次生成需 1–2 分钟（.NET Native）。

## Git

仓库位于 `C:\Users\cmach_socket\source\repos\PocketMail`（分支 `main`），GitHub 远程：`https://github.com/cmachsocket/PocketMail`，提交历史可用 `git log --oneline` 查看。

- `bin/`、`obj/`、`AppPackages/`、`.vs/`、`packages/`、`project.lock.json`、`*.pfx` 等生成物已在 `.gitignore` 中忽略。
- `tests/ProtocolTests` 的桌面测试不属于 VS2015 解决方案，但建议与源码一同提交。
- 后续提交请保持 `PocketMail/` 下源码为 **UTF-8 with BOM**（VS2015 在中文 Windows 上需要 BOM 才能正确读取中文字符串）；可用编辑器设置或 PowerShell 批量补 BOM：`[IO.File]::WriteAllText($path, [IO.File]::ReadAllText($path), (New-Object Text.UTF8Encoding($true)))`。
