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
├─ PocketMail/                   UWP 应用项目
│  ├─ PocketMail.csproj          双模式工程文件（VS2015 用 project.json；新版 MSBuild 用 PackageReference）
│  ├─ project.json               VS2015 / NuGet 3.x 依赖与运行时（含 ARM/AOT）
│  ├─ Package.appxmanifest       应用清单（internetClient 能力、手机身份、磁贴与启动画面）
│  ├─ App.xaml(.cs)              应用入口、全局样式、MailSession 单例
│  ├─ MainPage.xaml(.cs)         邮件列表 + 文件夹侧栏
│  ├─ MessagePage.xaml(.cs)      邮件详情
│  ├─ ComposePage.xaml(.cs)      写邮件 / 回复 / 转发
│  ├─ AccountPage.xaml(.cs)      账户设置
│  ├─ Assets/                    磁贴、应用商店与启动画面 PNG
│  ├─ Strings/zh-CN/Resources.resw  本地化资源占位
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
   ├─ FakeImapServer.cs / FakeSmtpServer.cs  本地回环的假 IMAP / SMTP 服务器
   ├─ TcpTransport.cs (TestSupport.cs)       TcpClient + SslStream 传输实现
   └─ ProtocolTests.csproj         以链接方式编译 PocketMail/Protocol 等源码
```

## 用 Visual Studio 2015 打开与运行

1. 安装 **Visual Studio 2015 Update 3**，勾选「通用 Windows 平台开发工具」以及 **Windows 10 SDK 10.0.14393**（项目目标版本）。建议同时安装 NuGet 3.5 或更高版本（VS2015 Update 3 自带）。
2. 双击 `PocketMail.sln`。首次打开时 VS2015 会根据 `project.json` 还原 NuGet 包并生成 `project.lock.json`（需要联网；如果还原失败，检查「工具 → NuGet 包管理器 → 程序包管理器设置」中的包源）。
3. 选择配置（`Debug` + `x86` 用于模拟器/本机，`ARM` 用于 Windows Phone 真机），将目标设为「设备」或手机模拟器，按 F5 部署运行。
4. 真机部署需在手机「设置 → 更新和安全 → 开发人员模式」中开启开发人员模式，并确保手机与电脑已连接/配对（Device Portal）。
5. 发布到商店前，请按自己的证书修改 `Package.appxmanifest` 中的 `Identity`（`Publisher`、`Name`、`PhoneProductId`）并配置签名。

> 若只需在本机快速查看 UI：在 VS2015 中把平台设为 `x86`，目标选「本地计算机」即可（UWP 应用也可以作为桌面窗口运行）。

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

## 构建验证与兼容性

- 本机未安装 VS2015，因此实际构建使用 Visual Studio 2026 的 MSBuild（18.x）完成：
  - `Debug|x86`、`Debug|x64` 编译、XAML 编译、清单校验、PRI 生成与 `.appx` 打包全部成功（0 警告 0 错误）；
  - `Debug|ARM` 在 MSBuild 18 上只差最后打包一步（新版打包工具要求目标 SDK ≤ 22621 才能打 ARM 包），代码与 XAML 编译正常；在 VS2015 + SDK 14393 下 `Debug|ARM` / `Release|ARM`（.NET Native）是标准配置。
- **VS2015 / SDK 14393 API 兼容性**：`ContentDialog.CloseButtonText` 与 `ContentDialog.DefaultButton` 属于后续 SDK 才加入的 `IContentDialog2`，Windows 10 SDK 14393 的元数据中并不存在（VS2015 编译会报 CS1061）。应用内所有对话框已改用 14393 就已提供的 `PrimaryButtonText` / `SecondaryButtonText`。在 VS2015 的 `Debug|ARM` 实际编译反馈中，除 4 处 `CloseButtonText` 外没有其它 C# 或 XAML 错误，该问题已修复。
- 同一份 `PocketMail.csproj` 的兼容方式：
  - **VS2015（VisualStudioVersion = 14.0）**：目标 SDK 取 `10.0.14393.0`，忽略 `PackageReference`，由 `project.json` 还原包；
  - **新版 MSBuild**：目标 SDK 取 `10.0.26100.0`，由带条件的 `PackageReference` 还原同样的包。
- 所有源码均保存为 **UTF-8 with BOM**，避免中文 Windows 下 VS2015 误按 GBK 读取中文字符串。

## 已知限制

- 单账户；没有多账户切换。
- 未实现 OAuth 2.0（见上文）；未实现 Gmail 的 XOAUTH2。
- 没有后台任务/推送/IDLE：新邮件需要进入应用后手动刷新（或重新打开文件夹）获取。
- 不支持解密 S/MIME、PGP 加密邮件（`multipart/encrypted` 会提示暂不支持）；`multipart/signed` 仅读取被签名的第一部分，不做签名验证。
- 不支持在服务器端更新已有草稿（每次保存都会追加一条新草稿）。
- 大附件会整体载入内存；发送/保存超大附件可能受手机内存限制。
- HTML 超过约 150 万字符时退回纯文本显示（`WebView.NavigateToString` 有大小限制）。
- 没有在真实 Windows Phone 设备或手机模拟器上进行 UI 自动化/人工点击测试；UI 行为（如系统返回键、`FileOpenPicker`/`FileSavePicker`、`PasswordVault`、`StreamSocket` 在 10586 真机上的表现）建议在 VS2015 模拟器或真机上再走一遍。

## Git

仓库位于 `C:\Users\cmach_socket\source\repos\PocketMail`（分支 `main`），提交历史可用 `git log --oneline` 查看。

- `bin/`、`obj/`、`AppPackages/`、`.vs/`、`packages/`、`project.lock.json`、`*.pfx` 等生成物已在 `.gitignore` 中忽略。
- `tests/ProtocolTests` 的桌面测试不属于 VS2015 解决方案，但建议与源码一同提交。
- 后续提交请保持 `PocketMail/` 下源码为 **UTF-8 with BOM**（VS2015 在中文 Windows 上需要 BOM 才能正确读取中文字符串）；可用编辑器设置或 PowerShell 批量补 BOM：`[IO.File]::WriteAllText($path, [IO.File]::ReadAllText($path), (New-Object Text.UTF8Encoding($true)))`。
