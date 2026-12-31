# C# 6 与 14393 / UWP 5.1.0 API 兼容性

面向 **VS2015（C# 6，.NET Native/CoreCLR UWP 5.1.0）+ Windows 10 SDK 14393 + W10M 15254 真机**。
原则：**能在 14393 编译通过、能在 15254 真机运行**才算数；新 SDK（26100）能编译只是交叉验证。

---

## 1. C# 6 语言边界（`<LangVersion>6</LangVersion>`）

**可用**：字符串插值 `$"..."`、空条件运算符 `?.`/`?[]`、`nameof(...)`、表达式体成员（方法/属性）、
自动属性初始化器、`using static`、异常筛选器 `catch ... when (...)`、索引初始化器 `new Dictionary<..> { ["k"] = v }`、
`async/await`、`Task`、可选参数、`readonly` 字段（构造器赋值）。

**不可用（C# 7+，VS2015 直接报语法错）**：

| 写法 | 替代 |
|---|---|
| `int.TryParse(s, out var n)` / `out int n` 内联声明 | 先声明变量再 `out n` |
| `(int, string) t = (1, "a")` 元组 / `ValueTuple` | 自定义类或两个变量 |
| `if (x is string s)` 模式匹配 | `var s = x as string; if (s != null)` |
| 局部函数 `int F() { ... }` | 私有方法或 `Func<>` |
| 默认字面量 `int x = default;` | `default(int)` |
| `using var f = ...;` | `using (var f = ...) { ... }` |
| 索引/范围 `arr[^1]`、`arr[1..3]` | 手动索引或 `Array.Copy` |
| `async Task Main` | `static void Main()` + `.GetAwaiter().GetResult()`（仅测试程序可用） |
| `_` 弃元、`switch` 表达式、记录类型、`init` | 传统写法 |
| 可空引用类型 `string?` | 不启用 |

注意：测试工程（`net10.0`）也必须设 `<LangVersion>6</LangVersion>`，这样链接进去的共享代码不会偷偷用新语法。

---

## 2. 已实测的 14393 / UWP 5.1.0 API 坑

### 2.1 `ContentDialog`（VS2015 报 CS1061）

14393 的 `IContentDialog`（在 `IContentDialog2` 之前）**没有** `CloseButtonText`、`DefaultButton`。
可用的按钮方式：

```csharp
var dialog = new ContentDialog
{
    Title = "删除邮件",
    Content = "确定要永久删除这封邮件吗？此操作无法撤销。",
    PrimaryButtonText = "删除",      // 14393 可用
    SecondaryButtonText = "取消"     // 14393 可用
};
var result = await dialog.ShowAsync();
if (result == ContentDialogResult.Primary) { ... }
```

- 不要写 `CloseButtonText`、`DefaultButton`；它们只存在于更高 SDK 的 `IContentDialog2`。
- 同一时刻只能显示一个 `ContentDialog`（`ShowAsync` 并发会抛异常）；在页面级用标志位避免重复点击弹两个。
- 升级 SDK 交叉验证（26100）时这些成员“看起来能用”，但 VS2015 会失败——**验收以 VS2015 为准**。

核对命令（在 14393 头文件里搜索成员）：

```powershell
Select-String -Path 'C:\Program Files (x86)\Windows Kits\10\Include\10.0.14393.0\winrt\windows.ui.xaml.controls.h' -Pattern 'CloseButtonText|PrimaryButtonText|SecondaryButtonText'
# 没有 CloseButtonText / DefaultButton 命中，只有 Primary/Secondary 等，即证实 14393 不可用
```

### 2.2 其他 UWP 5.1.0 缺失成员

| 编译报错（示例） | 原因 | 修复 |
|---|---|---|
| `'byte[]' does not contain a definition for 'LongLength'` | UWP 5.1.0 精简了数组 API | `(long)data.Length` |
| `'StackPanel' does not contain a definition for 'IsEnabled'` / `Grid` 同理 | 它们不是 `Control`，没有 `IsEnabled`（`UIElement.IsHitTestVisible` 语义不同） | 在子控件上逐个设 `IsEnabled` |
| `'TextBox' does not contain a definition for 'VerticalScrollBarVisibility'` | WPF 属性；UWP 在 `ScrollViewer` 上 | XAML 写 `ScrollViewer.VerticalScrollBarVisibility="Auto"`（attached property） |

规则：凡是拿不准的成员，先在 14393 的 `winrt\*.h` 里搜；再以 VS2015 `Debug|x86` 编译结果为准。

### 2.3 代码页 / 中文编码

```csharp
using System.Text;
// 在用到解码的类的静态构造函数里（不在 App 构造函数里，避免拖慢启动）
static TextUtil()
{
    Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
}
```

- 需要 NuGet 包 `System.Text.Encoding.CodePages 4.0.0`（UWP 5.1.0 依赖里包含/可解析）。
- 注册后可正常使用 `Encoding.GetEncoding("gb18030")`、`"gbk"`、`"big5"` 等（邮件中文编码很常见）。
- 放在 `App` 构造函数或启动同步路径里会拖慢首帧，且在调试器下被放大。

### 2.4 XAML / 绑定（VS2015 工具链）

- `x:Bind` 在 VS2015 支持；用于 `DataTemplate` 时模板需写 `x:DataType="local:ItemType"`。
  - `x:Bind` 默认 `OneTime`；需要随 `INotifyPropertyChanged` 更新的属性写 `Mode=OneWay`。
  - `x:Bind` 绑定的是页面/模板的数据类型，不是 `DataContext`；不要混用 `{Binding}` 的 DataContext 思路。
  - 派生显示属性（如 `Visibility`、`FontWeight`）放在模型/绑定对象上，用 `INotifyPropertyChanged` 通知。
- `ListView` 交互行点击：`IsItemClickEnabled="True"` + `ItemClick` 事件；纯选择用 `SelectionMode`。
- 文本/颜色/主题：优先 `{ThemeResource ...}` 或 `{StaticResource ...}`；暗色主题下对比度由主题资源保证。
- 布局按 **W10M 逻辑宽度 360**（常见 360×640/360×780 逻辑像素）设计：不要写死大于 360 的宽度；用 `Grid` 的 `*` 列与 `MinWidth`，避免横向溢出。
- 长文本 `TextBlock` 用 `TextWrapping="Wrap"` + `TextTrimming="CharacterEllipsis"` + `MaxLines`。
- `WebView`（老控件，不是 WebView2）：
  - `NavigateToString(html)` 显示邮件 HTML；对不可信 HTML 做基本清理（去脚本/事件/远程 iframe）。
  - 超大 HTML（实测 > 约 150 万字符）转纯文本兜底，避免 `NavigateToString` 失败/白屏。
  - 不执行/依赖外部 JS；不要在 WebView 里加载需要登录的远程页面。

### 2.5 存储与凭据

- 设置：`ApplicationData.Current.LocalSettings.Values["key"]`。
  - 复合值：`var v = new ApplicationDataCompositeValue(); v["Host"] = host; ...; settings.Values["account"] = v;`
  - 每次修改后要重新赋值（或整体替换）才能持久化；读出来的是副本。
  - 删除：`settings.Values.Remove("account")`。注意 `settings.dat` 是 ESE 数据库，**文件里可能残留已删除字节**，验证“账户已移除”要读设置/看 UI，不要对 `settings.dat` 做字符串搜索。
- 密码/授权码：只用 `Windows.Security.Credentials.PasswordVault`：
  ```csharp
  var vault = new PasswordVault();
  vault.Add(new PasswordCredential("AppName", userName, password)); // Resource 固定为应用名
  // 查找：vault.FindAllByResource(resource) / RetrievePassword()
  // 移除：vault.Remove(credential)
  ```
  - `FindAllByResource` 无结果/`Remove` 不存在时可能抛 `COMException`（`Element not found`），要 try/catch。
  - 不要用 `LocalSettings` 存明文密码，也不要写 `LocalSettings` 与 vault 不一致的状态（先写 vault 再写设置，失败时回滚）。
- 文件：用 `ApplicationData.Current.LocalFolder` / `TemporaryFolder` / `GetFileAsync` 或 `StorageFile` API；不要假设当前目录或 `System.IO` 桌面路径。

### 2.6 网络与线程

- `Windows.Networking.Sockets.StreamSocket`：`ConnectAsync(new HostName(host), port)` →
  `UpgradeToSslAsync(SocketProtectionLevel.Tls12, hostName)`（按需）；读写用 `DataReader`/`DataWriter` 或 `AsStreamForRead/Write`。
  记得 `using` 释放；超时用 `CancellationTokenSource`。
- 协议/解析层保持纯 .NET（不引用 `Windows.*`），便于桌面测试；网络适配层（`SocketTransport`）单独实现接口。
- UI 更新必须回 UI 线程：`Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => { ... })`（`Windows.UI.Core`）。
- 库代码用 `ConfigureAwait(false)`；UI 代码不要用。**不要** `.Result`/`.Wait()` 阻塞 UI 线程（必死锁）。
- 网络调用失败要映射成用户能看懂的文案（认证失败、授权码、超时、DNS、证书），不要直接把异常 `ToString()` 丢给用户。

### 2.7 生命周期、返回键、启动

```csharp
// App.OnLaunched：决定第一页
if (!AccountStore.HasAccount)
    rootFrame.Navigate(typeof(AccountPage));
else
    rootFrame.Navigate(typeof(MainPage));

// 返回键（仅当栈内可返回时显示）
SystemNavigationManager.Current.AppViewBackButtonVisibility = AppViewBackButtonVisibility.Visible;
SystemNavigationManager.Current.BackRequested += OnBackRequested; // 记得在导航/退出时正确管理
```

- `OnNavigatedTo` 中同步 `Frame.Navigate` 到另一页是**重入**调用，会被忽略；不要用它做“第一屏重定向”。
- 慢初始化延后到第一帧之后；启动时不要构造两棵页面树。
- `OnSuspending`：保存即时状态（如正在编辑的草稿、列表缓存不需要持久化）；`OnResuming`/激活恢复时检查数据刷新。
- `App` 里静态字段只用于小型跨页一次性信号（如“发送后刷新列表”“待删除邮件”），用完即清，避免状态泄漏。
- UWP 启动参数 `LaunchActivatedEventArgs`：普通启动无参数；不要依赖命令行参数。

---

## 3. 清单文件与资源

- `Package.appxmanifest`：
  - `TargetDeviceFamily` 同时包含 `Windows.Universal` 与 `Windows.Mobile`，`MinVersion=10.0.10586.0`，`MaxVersionTested=10.0.14393.0`。
  - `mp:PhoneIdentity`（PhoneProductId / PhonePublisherId 可全零 GUID）让 W10M 识别为手机应用。
  - 联网需要 `<Capability Name="internetClient" />`。
  - `Identity Name` 形如 `PocketMail.Mail`；`Publisher` `CN=PocketMail`（与证书/部署无关时 IDE 也可用）。
  - `DefaultLanguage="zh-CN"`；`Strings\zh-CN\Resources.resw` **与** `Strings\en-US\Resources.resw` 都要有并作为 `PRIResource`。
- `Properties\Default.rd.xml` 最小内容见 `templates/Default.rd.xml`；必须作为 `Content` 包含。缺它时 .NET Native 构建会警告“缺少运行时指令(rd.xml)文件”，且运行时反射/序列化可能被裁剪（本项目只用它消除警告并保证 .NET Native 编译通过）。
- 图标资源：Square44x44Logo、Square150x150Logo、Wide310x150Logo、Square71x71Logo、SplashScreen 620×300、StoreLogo 50×50 PNG；文件名与 manifest 引用一致。

## 4. 多账户 / OAuth 阶段补充的 14393 / UWP 5.1.0 事实

- **`System.Security.Cryptography` 不可直接依赖**：VS2015 的 UWP 5.1.0 工程编译 `OAuthClient.cs` 时会因该命名空间不可用而失败（`RandomNumberGenerator`、`SHA256` 等缺失）。解决：PKCE 的 SHA-256 用自包含 FIPS 180-4 实现（测试向量见 RFC 7636 Appendix B），随机数用 `Guid.NewGuid().ToByteArray()` 取字节；若要真随机可加专门的 NuGet 包。
- **`WebAuthenticationResult`（`Windows.Security.Authentication.Web`）在 14393 没有 `ErrorDetail` 属性**；可用成员为 `ResponseStatus`（Success / UserCancel / ErrorHttp 等）、`ResponseData`、`ResponseError`。
- **`HttpClient` / `StringContent` / `FormUrlEncodedContent` 可用**；`HttpMessageHandler` 抽象便于测试。构造表单时注意 `Uri.EscapeDataString` 会把空格编码为 `%20`（不是 `+`），测试断言按 `%20` 写。UWP 客户端不需要也不应包含 `client_secret`（公共客户端 + PKCE）。
- **XOAUTH2 细节**：IMAP 初始响应为 `base64("user=" + user + "\u0001auth=Bearer " + token + "\u0001\u0001")`；服务器通告 `SASL-IR` 时可随 `AUTHENTICATE XOAUTH2 <initial>` 一次发送，否则先发 `AUTHENTICATE XOAUTH2` 等 `+` 续行再发；若收到 `+` 错误挑战（base64）要回空行再读标签化的 `NO`。SMTP 用 `AUTH XOAUTH2 <initial>`；`334` 挑战后回空行读取最终响应；未通告 `XOAUTH2` 时应报明确错误而不是退回密码登录。
- **`WebAuthenticationBroker.AuthenticateAsync(WebAuthenticationOptions.None, authorizeUri, redirectUri)`** 可在 W10M 使用（需要清单里的 `internetClient`）；`redirectUri` 要与 Azure 应用注册的公共客户端重定向 URI 完全一致（例如 `https://login.microsoftonline.com/common/oauth2/nativeclient`）。
- **旧式 csproj**：新增源文件必须显式加入 `<Compile Include>`；`ProtocolTests` 测试工程同样需要显式链接新增的纯 C# 文件。`Protocol\*.cs` 通配符只覆盖协议目录。
