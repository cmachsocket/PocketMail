# 轻邮 PocketMail

一个用 **Visual Studio 2015** 开发的 Windows Phone / Windows 10 UWP 邮箱客户端（C# + XAML，多账户 + 聚合收件箱 + Microsoft OAuth）。

- **项目位置**：`C:\Users\cmach_socket\source\repos\PocketMail`
- **解决方案**：`PocketMail.sln`（VS2015，Format Version 12.00）
- **目标平台**：Windows 10 Mobile / Windows 10（UAP，最低 10.0.10586，VS2015 目标 SDK 10.0.14393）
- **依赖**：`Microsoft.NETCore.UniversalWindowsPlatform 5.1.0`、`System.Text.Encoding.CodePages 4.0.0`
- **语言版本**：C# 6（`<LangVersion>6</LangVersion>`，与 VS2015 自带编译器一致）

## 功能

- **多邮箱账户**：可保存并同时登录多个邮箱账户；「账户设置」页显示已保存账户列表，可点选编辑、点「＋ 添加新账户」新增、或带确认地移除账户。密码、访问令牌与刷新令牌使用系统 `PasswordVault` 保存（按账户区分），其余设置保存在 `ApplicationData.LocalSettings`（旧版单账户数据首次加载时自动迁移）。
- **聚合收件箱（可选包含垃圾邮件）**：侧栏首项为「聚合收件箱」，把各账户的收件箱按时间倒序合并显示，每行显示所属账户徽标；多账户时默认进入聚合收件箱。侧栏底部的「聚合时包含垃圾邮件」复选框可切换是否同时合并各账户的垃圾邮件文件夹，开关状态会持久化。
- 邮箱账户配置与登录验证：邮箱地址、发件人名称、密码/授权码；内置 QQ、163、126、yeah.net、139、新浪、阿里、Outlook/Hotmail、Office 365 / Microsoft 365、Gmail、iCloud、Yahoo 等常用服务商预设，支持自动识别域名与完全手动配置（IMAP / SMTP 主机、端口、SSL/TLS、STARTTLS、不加密、登录用户名）。
- **Outlook OAuth 2.0（XOAUTH2）**：Outlook / Hotmail 与 Office 365 预设提供「使用 Microsoft 账户授权登录（OAuth）」复选框，通过 `WebAuthenticationBroker` + 授权码 + PKCE 获取访问/刷新令牌，IMAP `AUTHENTICATE XOAUTH2` 与 SMTP `AUTH XOAUTH2` 使用访问令牌，令牌过期时自动用刷新令牌续期并写回存储。OAuth 客户端 ID 为占位符（见下文配置步骤），未配置时可继续使用密码/应用密码登录。
- 写邮件页在存在多个账户时显示「发件人」下拉框，可选择用哪个账户发送并保存草稿；从聚合列表回复/转发时自动使用该邮件所属的账户。
- 文件夹列表（SplitView 侧栏）：自动识别收件箱、已发送、草稿箱、已删除、垃圾邮件、归档（优先使用 `\Sent` 等 special-use 属性，其次按常见中英文名称匹配），支持中文/自定义文件夹（IMAP 修改版 UTF-7）。
- 邮件列表：每页 25 封、由新到旧、加载更多、刷新、未读加粗/未读色条、星标、发件人首字头像、相对日期。
- 邮件详情：拉取完整 MIME 内容，自动解析纯文本 / HTML / `multipart/alternative` / `multipart/related` / `multipart/mixed` / `multipart/signed`，GBK/GB2312/GB18030/Big5 等编码，RFC 2047 编码头、RFC 2231 参数、base64 / quoted-printable；`cid:` 内嵌图片自动转成 `data:` 直接显示；HTML 经脚本/事件属性清理后交给 WebView 渲染。
- 附件：详情页点击附件通过 `FileSavePicker` 保存；写信页通过 `FileOpenPicker` 多选添加（单个 ≤ 20 MB、总计 ≤ 25 MB、最多 10 个）。
- 写邮件 / 回复 / 全部回复 / 转发：自动填写收件人、主题前缀（`Re:` / `Fwd:`，不重复添加）、引用正文、`In-Reply-To` / `References`，转发保留附件。
- 发送：SMTP（AUTH LOGIN / PLAIN，或 OAuth 账户的 AUTH XOAUTH2；SSL/TLS、STARTTLS），发送成功后在后台把副本 `APPEND` 到「已发送」；发送后提示副本保存结果。
- 草稿：保存到「草稿箱」（带 `\Draft` 标记并保留密送头）。
- 删除：移动到「已删除」（优先 `MOVE`，否则 `COPY + \Deleted + EXPUNGE`），在「已删除」中永久删除（`UID EXPUNGE` / `EXPUNGE`）。
- 已读/未读、星标切换；在列表与详情之间同步状态。
- 网络异常、超时、认证失败、协议错误均映射为中文提示；读操作在连接被服务器断开后自动重连并重试一次。
- **WebDAV 日历与联系人导入**：侧栏新增「日历与联系人导入」入口。填写 WebDAV 地址（可分别指定日历目录与联系人目录，也支持直接填写单个 `.ics`/`.vcf` 文件地址）和用户名/密码后，应用通过 `PROPFIND` 递归发现文件，解析 iCalendar（`VCALENDAR`/`VEVENT`）与 vCard（2.1/3.0/4.0），将日程写入系统日历中的指定日历（默认「轻邮导入」），将联系人写入系统「人脉」中应用自己的指定联系人分组（默认「轻邮导入」）。支持重复导入更新（按稳定 RemoteId/RoamingId 去重）、进度与结果摘要、错误/警告提示；需要清单中的 `appointments` 与 `contacts` 能力。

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
│  ├─ Package.appxmanifest       应用清单（internetClient + appointments + contacts 能力、手机身份、磁贴与启动画面）
│  ├─ Properties/Default.rd.xml  .NET Native 运行时指令（ARM Debug / 全部 Release 使用）
│  ├─ App.xaml(.cs)              应用入口、全局样式、MailHub（多账户会话集合）；按是否已配置账户选择首屏
│  ├─ MainPage.xaml(.cs)         邮件列表 + 文件夹/账户侧栏 + 聚合收件箱 + 垃圾邮件开关 + 日历联系人导入入口
│  ├─ MessagePage.xaml(.cs)      邮件详情（按账户选择会话）
│  ├─ ComposePage.xaml(.cs)      写邮件 / 回复 / 转发（多账户时可选择发件账户）
│  ├─ AccountPage.xaml(.cs)      账户管理（列表、添加、编辑、移除、Outlook OAuth 授权）
│  ├─ DavImportPage.xaml(.cs)    WebDAV 日历与联系人导入页（地址/凭据/目标名称/进度/结果）
│  ├─ Assets/                    磁贴、应用商店与启动画面 PNG
│  ├─ Strings/zh-CN|en-US/Resources.resw  中英文资源字符串（同时保证 PRI 生成无警告）
│  ├─ Common/                    ObservableObject、错误提示映射、格式化工具
│  ├─ Models/                    MailAccount、MailFolder、DavImportModels（导入请求/进度/结果/写入接口）、UI 绑定模型
│  ├─ ViewModels/                MainViewModel
│  ├─ Services/
│  │  ├─ SocketTransport.cs      UWP StreamSocket 传输（TLS 1.2 / STARTTLS）
│  │  ├─ MailSession.cs          会话层：登录、OAuth 令牌续期、分页、标记、删除、发送、草稿、自动重连
│  │  ├─ MailHub.cs              按邮箱地址管理多个 MailSession
│  │  ├─ AggregateInbox.cs       聚合收件箱：多账户合并排序、去重、分页、可选垃圾邮件、单账户失败不拖累其它账户
│  │  ├─ WebDavImportService.cs  WebDAV 文件发现/下载/解析编排、去重与写入调用
│  │  ├─ SystemCalendarWriter.cs UWP 平台适配：写入系统日历（按 RoamingId 更新）
│  │  ├─ SystemContactWriter.cs  UWP 平台适配：写入应用自己的系统联系人分组（按 RemoteId 更新）
│  │  ├─ ServerPresets.cs        服务商预设（含 Outlook / Office 365）
│  │  ├─ OutlookOAuthSettings.cs Outlook OAuth 客户端 ID / 租户占位配置
│  │  └─ AccountStore.cs         多账户 LocalSettings + PasswordVault 持久化（含异步包装）
│  └─ Protocol/                  纯 C# 协议层（不依赖 UWP，可单独测试）
│     ├─ IMailTransport.cs / BufferedTransport.cs   流抽象、超时、按行/字面量读取
│     ├─ ImapClient.cs / ImapModels.cs / ImapUtf7.cs  IMAP4rev1（UIDPLUS、MOVE、ID、STARTTLS、XOAUTH2）
│     ├─ SmtpClient.cs             SMTP 提交（AUTH LOGIN/PLAIN/XOAUTH2、STARTTLS、点填充）
│     ├─ OAuthClient.cs           OAuth 2.0 授权码 + PKCE、令牌交换/刷新、XOAUTH2 串构造
│     ├─ MimeParser.cs / MimeHeaders.cs / MimeModels.cs  MIME 解析
│     ├─ MimeBuilder.cs / ComposeFactory.cs              组信与回复/转发草稿
│     ├─ WebDavClient.cs          WebDAV PROPFIND 递归发现、Multi-Status 解析、Basic 认证与重定向跟随
│     ├─ IcsParser.cs / IcsModels.cs                    iCalendar VEVENT 解析（时区、RRULE、VALARM）
│     ├─ VCardParser.cs / VCardModels.cs                vCard 2.1/3.0/4.0 解析（QP、折叠行、结构化字段）
│     └─ TextUtil.cs / MailExceptions.cs                 编码、RFC 2047/2231、HTML、日期、异常
└─ tests/ProtocolTests/          桌面端验证用控制台测试（net10.0，不参与 VS2015 解决方案）
   ├─ Program.cs                  741 项断言
   ├─ FakeImapServer.cs / FakeSmtpServer.cs  本地回环的假 IMAP / SMTP 服务器（测试与 `--serve` 界面联调共用）
   ├─ FakeWebDavServer.cs         本地回环的假 WebDAV 服务器（PROPFIND/GET/Basic 认证/重定向）
   ├─ WebDavTests.cs              ICS/vCard/WebDAV/导入服务单元与集成测试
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

- 本应用通过 **IMAP + SMTP** 登录：默认使用「邮箱地址 + 密码/授权码」；**Outlook / Office 365 预设另支持 OAuth 2.0（XOAUTH2）网页授权**。同一个应用可保存多个账户，各自独立登录并共用聚合收件箱。
- **QQ 邮箱、网易 163/126/yeah.net 邮箱**：必须先在网页版设置中开启 IMAP/SMTP 服务，生成**授权码**，在密码框中填写授权码（不是登录密码）。
- **139、新浪、阿里邮箱**：通常需在网页版开启 IMAP/SMTP 服务后使用登录密码或专用密码/授权码。
- **Outlook / Hotmail / Live / MSN、Office 365 / Microsoft 365**：微软已逐步停用个人邮箱的基础密码认证。推荐选择 Outlook / Office 365 预设后勾选「使用 Microsoft 账户授权登录（OAuth）」（需先按下文配置 OAuth 客户端 ID）；也可以尝试在微软账户安全设置中开启两步验证并生成**应用密码**填到密码框，失败时请改用 OAuth 或更换邮箱。
- **Gmail、iCloud、Yahoo**：部分账户已停用或限制基础密码认证，通常需要应用专用密码；若提示登录失败，请改用仍支持授权码登录的邮箱。应用内账户页对每个服务商都有对应的提示文字。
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
| Office 365 / Microsoft 365 | outlook.office365.com:993 SSL/TLS | smtp.office365.com:587 STARTTLS |
| Gmail | imap.gmail.com:993 SSL/TLS | smtp.gmail.com:587 STARTTLS |
| iCloud | imap.mail.me.com:993 SSL/TLS | smtp.mail.me.com:587 STARTTLS |
| Yahoo | imap.mail.yahoo.com:993 SSL/TLS | smtp.mail.yahoo.com:465 SSL/TLS |

其他域名在「自动识别」下按 `imap.<域名>:993` / `smtp.<域名>:465` 猜测，可在「手动配置服务器」中覆盖。

### Outlook OAuth 2.0 配置（可选）

应用不内置任何客户端密钥或客户端 ID（`PocketMail/Services/OutlookOAuthSettings.cs` 中 `ClientId = ""` 为占位符），因此**不配置时 OAuth 复选框会提示尚未配置**，但 Outlook / Office 365 仍可用应用密码方式登录。启用 OAuth 的步骤：

1. 在 Azure 门户（Microsoft Entra ID → 应用注册）注册一个应用，账户类型选择支持个人 Microsoft 账户与组织账户（`common` 租户）。
2. 添加**移动和桌面应用程序**平台，重定向 URI 设为 `https://login.microsoftonline.com/common/oauth2/nativeclient`（与 `OAuthConfig.MicrosoftNativeRedirectUri` 一致）；这是公共客户端，不需要客户端密码。
3. 添加委派权限：`offline_access`、`IMAP.AccessAsUser.All`、`SMTP.Send`（Graph 与 Office 365 Exchange Online 权限下均可），并授予管理员同意（组织账户需要）。
4. 把应用（客户端）ID 填入 `PocketMail/Services/OutlookOAuthSettings.cs` 的 `ClientId`（如使用非 `common` 租户，同时修改 `Tenant`），重新构建。
5. 账户页选择「Outlook / Hotmail」或「Office 365 / Microsoft 365」预设，勾选「使用 Microsoft 账户授权登录（OAuth）」，点击「登录并保存」后由 `WebAuthenticationBroker` 打开微软登录页；授权成功后应用用授权码 + PKCE 换取访问/刷新令牌，再以 `AUTHENTICATE XOAUTH2` / `AUTH XOAUTH2` 验证 IMAP/SMTP。访问令牌过期时用刷新令牌自动续期并写回 `PasswordVault`。

注意：OAuth 交互流程需要真实微软账户与客户端 ID，**本次未在真机/真实微软服务上验证**；协议层的 PKCE、授权 URL、令牌交换/刷新、IMAP/SMTP XOAUTH2 已由假 HTTP 处理器与假服务器测试覆盖（`OAuth2 helpers & token client`、`ImapClient XOAUTH2`、`SmtpClient XOAUTH2`、`MailSession OAuth refresh & logout`）。

## 协议层与测试

`PocketMail/Protocol/` 与 `Services/MailSession.cs` 不引用任何 `Windows.*` API，因此可以在桌面 .NET 上直接验证。`tests/ProtocolTests` 用 `TcpClient` + `SslStream` 实现同一 `IMailTransport` 接口，并内置了支持 IMAP / SMTP 的本地假服务器（明文、STARTTLS、隐式 TLS 三种模式），端到端覆盖：

- 修改版 UTF-7 编解码（包含 RFC 3501 示例）；
- RFC 2047 编码头（UTF-8 / GBK / Q / B）、原始 GBK / UTF-8 头、日期格式、HTML 实体与清理、地址解析；
- MIME：单部分、`multipart/alternative` + `related` + `cid:` 内嵌图、混合附件、RFC 2231 / 续行 / 原始 GBK 文件名、`multipart/signed`、嵌套 `message/rfc822`、LF 换行、未闭合边界、坏 base64、折行主题等；
- 组信后重新解析的往返校验（7-bit 安全、长中文主题、中文主题/附件名、二进制附件、Bcc 处理）；
- 回复 / 全部回复 / 转发的收件人、主题前缀、引用、附件与 `References`；
- SMTP：AUTH LOGIN / PLAIN、错误密码、无 AUTH、拒绝收件人、DATA 点填充与还原、554 拒绝、STARTTLS、隐式 TLS、连接失败；
- IMAP：CAPABILITY、LOGIN 失败、LIST（含中文文件夹、`\Noselect`）、SELECT / EXAMINE、FETCH 头部摘要（字面量解析、FLAGS、INTERNALDATE、日期回退）、UID FETCH 全文、STORE、MOVE、`COPY + EXPUNGE` 回退路径、UID EXPUNGE、APPEND、ID（网易要求）、STARTTLS、隐式 TLS、LOGOUT；
- `MailSession` 端到端：登录、文件夹映射与排序、60 封邮件分页（25/25/10）、全文、已读/星标、删除到已删除及永久删除、带密送与两个附件的发送及 SMTP 字节校验、已发送副本、失败不落副本、草稿、断线后读操作自动重连、STARTTLS 模式下的完整收发；
- OAuth 2.0 / XOAUTH2：PKCE（RFC 7636 测试向量）、XOAUTH2 初始响应、授权 URL、重定向解析（state 校验与错误）、令牌交换/刷新/错误映射（假 `HttpMessageHandler`）、`MailAccount` OAuth 选项、IMAP XOAUTH2（SASL-IR 与两步式、错误令牌）、SMTP XOAUTH2（成功/错误/未提供机制）、`MailSession` 过期令牌自动刷新与 `AccountUpdated`、`LogoutAsync`；
- 多账户与聚合：`MailHub` 多会话登录/查找/移除；`AggregateInboxService` 多账户合并排序、分页（`HasMore`）、去重、可选垃圾邮件开关、单账户失败不影响其它账户结果；
- WebDAV 日历与联系人导入：iCalendar 解析（UTC/TZID+VTIMEZONE/浮动时间、全天日期、DURATION、RRULE 常用规则、VALARM、与会者、状态/隐私/透明）、vCard 2.1/3.0/4.0（N/FN/ORG/ADR/TEL/EMAIL/URL/BDAY、引号打印编码、折叠行、多卡文件、GBK）；WebDAV Multi-Status 解析与相对/绝对 href 解码；假 WebDAV 服务器上的真实 HTTP 集成测试（递归 Depth:1 PROPFIND、Basic 认证、重定向保留方法与认证头、401/404、最大资源限制、独立/共享目录、直接文件 URL、空目录、重复 UID 去重、写入器异常/部分失败汇总、参数校验与取消）。

运行方式（需要 .NET 10 SDK，仅用于测试，与 VS2015 无关）：

```powershell
cd C:\Users\cmach_socket\source\repos\PocketMail
dotnet run --project tests\ProtocolTests\ProtocolTests.csproj -c Release
# 可传入名称子串只跑某一组： dotnet run --project tests\ProtocolTests -c Release -- ImapClient
```

当前结果：**741 项检查全部通过**（`TOTAL: 741 passed, 0 failed`）。

**配合假服务器在本机联调真实 UWP 界面：**

```powershell
# 在后台启动假 IMAP（14300）、假 SMTP（25250）与假 WebDAV（14380），
# 预置收件箱 5 封、已发送、草稿、1 封垃圾邮件示例，以及 /dav/cal 与 /dav/card 下的示例 .ics/.vcf
tests\ProtocolTests\bin\Release\net10.0\ProtocolTests.exe --serve 14300 25250
# 可再启动一个不同账号/端口的假服务器用于多账户联调（参数：imap 端口、smtp 端口、用户名、密码、dav 端口）
tests\ProtocolTests\bin\Release\net10.0\ProtocolTests.exe --serve 14301 25251 second@example.com password123 14381
```

在账户页手动配置 127.0.0.1:14300 / 25250（不加密）即可完成登录、收件箱、读信、回复、发送、草稿、删除等流程；要验证多账户与聚合收件箱，再在账户设置中「＋ 添加新账户」添加第二个账户（127.0.0.1:14301 / 25251）。要联调日历/联系人导入：侧栏打开「日历与联系人导入」，填写 WebDAV 地址 `http://127.0.0.1:14380/dav/`（或分别填写 `/dav/cal/` 与 `/dav/card/`），用户名 `davuser`、密码 `davpass`。

如果**不通过 VS2015 调试**、而是用 `Add-AppxPackage -Register` 直接运行本地 x86 构建（如 `dotnet`/MSBuild 的 `bin\x86\Debug\AppxManifest.xml` 布局注册）连接本机回环假服务器，需要先给包添加回环豁免（测试后移除）：

```powershell
cmd /c "CheckNetIsolation.exe LoopbackExempt -a -n=pocketmail.mail_2n7kbm4x0d6ng"
# 测试结束移除： cmd /c "CheckNetIsolation.exe LoopbackExempt -d -n=pocketmail.mail_2n7kbm4x0d6ng"
```

测试完成后在账户设置中移除测试账户即可清除本机保存的测试数据。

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
  - **多账户 / 聚合收件箱 / 发件账户切换 UI 走查（本地 x86 + 两个假服务器，UIA 自动化）**：
    - 首屏正常渲染「账户设置」；手动配置 127.0.0.1:14300 / 25250（`user@example.com` / `password123`，显示名「主账户」）登录成功，单账户时收件箱直接显示该账户邮件，标题为该账户「收件箱」；
    - 进入账户设置，已保存账户列表显示「主账户 <user@example.com>」；点「＋ 添加新账户」后表单清空，添加第二个账户 `second@example.com`（127.0.0.1:14301 / 25251，显示名「第二账户」）成功；
    - 返回主页面：账户标题变为「2 个账户」，侧栏显示「聚合收件箱」以及两个账户分组（组头 ＋ 各自文件夹），默认选中聚合并把两个账户的收件箱按时间合并为 10 行，每行带所属账户徽标；页面标题为「聚合收件箱」；
    - 勾选侧栏底部「聚合时包含垃圾邮件」：聚合列表刷新为 12 行，两个账户各多出 1 封「限时优惠（垃圾邮件示例）」；切到某账户的「垃圾邮件」文件夹只显示该账户的垃圾邮件，再切回「聚合收件箱」恢复包含垃圾邮件的聚合视图；
    - 从聚合列表打开「欢迎使用轻邮」进入详情页（正文、回复按钮正常）→ 点「回复」进入写信页：存在多个账户时显示发件人下拉框，默认选中该邮件所属的「第二账户 <second@example.com>」，发件人行显示「发件人：第二账户 <second@example.com>」；切换下拉框到「主账户 <user@example.com>」后发件人行同步更新；
    - 测试后已停止假服务器并清除本机注册的测试应用数据（本机 `PocketMail` 包已注销、回环豁免已移除）。
  - **WebDAV 日历与联系人导入 UI + 系统存储验证（本地 x86 + 假 WebDAV 服务器，UIA 自动化）**：
    - 使用 `--serve` 启动假 IMAP/SMTP/WebDAV，登录后从侧栏进入「日历与联系人导入」，填写 `http://127.0.0.1:14380/dav/`、`davuser`/`davpass` 并点击「开始导入」；页面显示「导入完成」与统计摘要。
    - 首次运行发现：日历成功写入 3 个日程，但联系人返回 `E_ACCESSDENIED`。原因是 `ContactStoreAccessType.AllContactsReadWrite` 仅对微软特批应用开放；已改为 `AppContactsReadWrite`（写入应用自己的联系人分组，并设置 `OtherAppReadAccess=Full` 让系统可见）。修正后第二次导入：日历按 RoamingId 更新 3 个已有日程（新增 0、更新 3），联系人新增 2 位（`.vcf` 2 个文件、2 位联系人、失败 0）。
    - 通过 Windows Runtime 查询系统存储确认：系统日历中存在「轻邮导入」日历及 3 个日程（标题、开始时间、时长、地点、RoamingId 均正确，包含全天日程与子目录日程）；系统联系人中存在「轻邮导入」分组及 2 位联系人（姓名、公司、电话、邮箱、RemoteId 正确，含子目录 vCard）。
    - 测试后已删除系统日历/联系人分组中的「轻邮导入」测试数据，注销本机包并移除回环豁免、停止假服务器。**新功能尚未在 Lumia 950 真机上点测**（ARM 构建已编译通过）。
- 新版 MSBuild（VS2026 / MSBuild 18）仍可构建本工程：`Debug|x86`、`Debug|x64` 编译、清单校验、PRI 生成与 `.appx` 打包全部成功（0 警告 0 错误）。`Debug|ARM` 在 MSBuild 18 上只差最后打包一步（新版打包工具要求目标 SDK ≤ 22621 才能打 ARM 包），代码与 XAML 编译正常。
- **VS2015 / SDK 14393 API 兼容性**：`ContentDialog.CloseButtonText` 与 `ContentDialog.DefaultButton` 属于后续 SDK 才加入的 `IContentDialog2`，Windows 10 SDK 14393 的元数据中并不存在（VS2015 编译会报 CS1061）。应用内所有对话框已改用 14393 就已提供的 `PrimaryButtonText` / `SecondaryButtonText`。在 VS2015 的 `Debug|ARM` 实际编译反馈中，除 4 处 `CloseButtonText` 外没有其它 C# 或 XAML 错误，该问题已修复。
- **首屏卡死加固（针对真机“首屏偶尔卡死、多次重启恢复”）**：
  - 现象：在 Lumia 950 上应用偶尔停在首屏无响应，多次重启后恢复；Device Portal 未发现崩溃转储（`CrashDumps: []`）。
  - 排查：启动路径原先在首帧渲染前于 UI 线程同步访问 `PasswordVault`（`AccountStore.Load` / `HasAccount` 的调用链），另有一处 `MailSession.Logout()` 在 UI 线程同步调用 `_gate.Wait()`（唯一一处同步等待）。
  - 修复：账户/令牌读取与保存全部改为异步包装（`Task.Run` 执行 `PasswordVault`/设置读写，COM 单元异常时回退 UI 线程）；首屏页面在 `OnNavigatedTo` 先 `await Task.Delay(40)` 让首帧完成渲染后再加载账户；`Logout` 改为 `LogoutAsync`（`WaitAsync`），代码中不再有任何同步等待；初始化用 generation 计数丢弃过期结果，错误显示在页面上可重试。**根因未在真机上被直接证实（无法观察手机屏幕），该修复已通过代码审计与本地 x86 运行验证，待真机复测。**
- **Windows 10 Mobile 可用性注意点**：
  - ARM 的 Debug/Release 都走 .NET Native（原因见上文）；CoreCLR 调试运行时在本测试机上会以 `0xc0000135` 退出；
  - 首屏按账户状态直接路由（未配置账户 → 账户设置页），不再构建两个页面；
  - `ContentDialog` 只使用 14393 已有的按钮属性（`PrimaryButtonText` / `SecondaryButtonText`），在无 `CloseButtonText` 的运行时上显示正常（已在 14393 目标上验证）；
  - `Properties/Default.rd.xml` 已加入工程（.NET Native 运行时指令，模板默认值）；
  - 代码页（GBK / GB18030 / Big5 等）的注册延迟到首次文本解码（`TextUtil` 静态构造函数）时才执行，App 构造与首屏不承担这部分初始化开销；
  - 多账户登录按账户顺序进行；首屏先显示聚合/文件夹占位与加载指示，再逐个登录。若某个账户登录失败，其它账户仍会显示，错误以中文提示列在列表上方，可点「重试」或进入账户设置修正；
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
  - GitHub Actions：`.github/workflows/skill-tests.yml` 在 `windows-latest` 上每次 push / PR 运行同一套 skill 单元测试，并运行 `tests/ProtocolTests` 协议测试（当前 741 项断言）。
- **使用方式**：新开 w10m / VS2015 UWP 任务时直接说需求即可触发该 skill（或让 AI “读取 w10m-uwp-dev skill”）；第一步运行 `scripts/probe-environment.ps1`，之后严格按 `references/workflow.md` 的阶段门推进。
- **本仓库内的脚本验证记录**（Windows PowerShell 5.1 实跑）：`probe-environment.ps1` 语法解析通过、运行 0 FAIL；`build-vs2015.ps1` 用 VS2015 构建 `Debug|x86`（`-Rebuild`，仅剩预期的 APPX0101 签名错误）与 `Debug|ARM`（.NET Native，仅 APPX0101），并用现代 MSBuild 18 构建 `Debug|x86`（0 警告 0 错误）；`ensure-utf8-bom.ps1 -Check` 通过；`ui-automation-helpers.ps1` 可正常加载；`device-portal.ps1` 在手机当前不可达时返回明确错误与退出码 1。另外记录了 CLI 增量构建遗留 `MakeAppx` 映射错误时用 `-Rebuild` 复现稳定结果的注意事项。

## 已知限制

- Outlook OAuth 2.0 需要自行在 Azure 注册应用并把客户端 ID 填入 `OutlookOAuthSettings.cs`（默认空占位）；**OAuth 交互登录未在真机/真实 Microsoft 服务上验证**，但客户端 ID 未配置时仍可用密码/应用密码方式登录 Outlook / Office 365。未实现 Gmail 的 OAuth/XOAUTH2（仍仅支持应用密码）。
- 账户页的 OAuth 复选框仅对 Outlook / Office 365 预设显示；手动配置服务器时按密码/授权码方式登录。
- 多账户为**顺序登录**：账户较多或某个账户网络超时时，首屏聚合列表要等所有账户登录尝试结束（每个网络连接超时 30 秒、读取超时 60 秒）后才显示；失败账户的错误列在列表上方，可重试或进入账户设置修正。聚合收件箱目前只合并各账户的「收件箱」和可选的「垃圾邮件」，不合并已发送/归档/自定义文件夹。
- 聚合收件箱每加载一页（25 封）需要从每个账户各拉取 `offset+25` 封摘要并合并；账户多时刷新流量与耗时随之增加，尚无缓存/后台同步。
- 启动时的「首屏卡死」加固（PasswordVault 移出 UI 线程、首帧后延迟加载、`LogoutAsync` 取代同步等待）尚未在真机上复现验证根因是否完全消除。
- 没有后台任务/推送/IDLE：新邮件需要进入应用后手动刷新（或重新打开文件夹）获取。
- 不支持解密 S/MIME、PGP 加密邮件（`multipart/encrypted` 会提示暂不支持）；`multipart/signed` 仅读取被签名的第一部分，不做签名验证。
- 不支持在服务器端更新已有草稿（每次保存都会追加一条新草稿）。
- 大附件会整体载入内存；发送/保存超大附件可能受手机内存限制。
- HTML 超过约 150 万字符时退回纯文本显示（`WebView.NavigateToString` 有大小限制）。
- 真机上已验证 ARM 构建（.NET Native）通过调试器和 Device Portal 普通方式都能启动并稳定运行；但受限于无法远程操作手机屏幕，尚未在真机上实际填写服务商授权码完成登录/收发，附件选择/保存（`FileOpenPicker` / `FileSavePicker`）、系统返回键、真实服务商的 SSL/TLS 登录等也未逐项点测。`Debug|ARM` 首次生成需 1–2 分钟（.NET Native）。
- WebDAV 导入当前仅支持 HTTP Basic 认证；不支持 Digest/NTLM/OAuth、客户端证书、CalDAV/CardDAV 自动发现（`.well-known` / principal 发现）或非 WebDAV 的 CalDAV REPORT 查询，需要填写实际存放 `.ics`/`.vcf` 的 WebDAV 目录或文件地址。发现采用递归 `PROPFIND Depth: 1`，默认限制 2000 个文件、集合深度 8、单文件 5 MB，嵌套集合请求失败会被跳过并记录到摘要。
- 日历/联系人导入只解析 `VCALENDAR` 中的 `VEVENT` 与 vCard 联系人；忽略 `VTODO`/`VJOURNAL`、附件、头像/`PHOTO`、`GEO`、自定义 X- 属性。iCalendar 重复规则支持常用 `DAILY/WEEKLY/MONTHLY/YEARLY`、`INTERVAL`、`COUNT`、`UNTIL`、`BYDAY`、`BYMONTHDAY`、`BYMONTH`，但不支持 `EXDATE`、`RDATE`、`BYSETPOS`、每月最后一个工作日等复杂规则；`RECURRENCE-ID` 覆盖项会作为独立日程导入。Windows 10 Mobile 上联系人分组使用 `AppContactsReadWrite` + `OtherAppReadAccess=Full`，其他应用/系统人脉的可见性由系统策略决定；新导入功能已在本地 x86 上验证真实系统存储，尚未在 Lumia 真机上验证。

## Git

仓库位于 `C:\Users\cmach_socket\source\repos\PocketMail`（分支 `main`），GitHub 远程：`https://github.com/cmachsocket/PocketMail`，提交历史可用 `git log --oneline` 查看。

- `bin/`、`obj/`、`AppPackages/`、`.vs/`、`packages/`、`project.lock.json`、`*.pfx` 等生成物已在 `.gitignore` 中忽略。
- `tests/ProtocolTests` 的桌面测试不属于 VS2015 解决方案，但建议与源码一同提交。
- 后续提交请保持 `PocketMail/` 下源码为 **UTF-8 with BOM**（VS2015 在中文 Windows 上需要 BOM 才能正确读取中文字符串）；可用编辑器设置或 PowerShell 批量补 BOM：`[IO.File]::WriteAllText($path, [IO.File]::ReadAllText($path), (New-Object Text.UTF8Encoding($true)))`。
