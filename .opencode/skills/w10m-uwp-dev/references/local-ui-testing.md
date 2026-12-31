# 本地 x86 真实 UI 测试（UI Automation 自测）

没有 W10M 模拟器（Windows Home 无 Hyper-V）时，在**本机 x86 目标**上运行真实的 UWP 应用，用 Windows UI Automation
驱动界面、用假服务器做后端，是验证 UI 流程最可靠的方式。验证过的界面流程再上真机。

---

## 1. 为什么可行

- 同一个工程、同一份 XAML/C#，`Debug|x86` 用 CoreCLR 在本机桌面窗口（UWP 应用窗口）运行。
- 在 **VS2015 调试器**下运行时，UWP 的 loopback 限制对调试进程放行，可以直接连 `127.0.0.1` 的假 IMAP/SMTP 服务器。
- 桌面屏幕、窗口位置、UIA 坐标都是本机可控的；测试脚本可重复执行。

---

## 2. 前置：假服务器 `--serve` 模式

协议测试工程（见 `workflow.md` Phase 3）以 `--serve` 启动，在本地端口起假 IMAP/SMTP 并写入种子数据：

```powershell
# 例：默认端口 14300 / 25250，账号 user@example.com / password123
dotnet run --project tests\ProtocolTests\ProtocolTests.csproj -c Release -- --serve
```

- 种子数据：收件箱多封（未读/已读、星标/未星标、中文主题、超长主题、很旧的日期）、已发送 1 封、草稿 1 封。
- 假服务器是明文服务（测试时账号里选“无加密”），不要在有真实邮箱的配置下使用。
- 记录 PID 以便结束后清理；脚本/命令中不要把测试密码写进仓库文件。

---

## 3. 启动真实 UWP 应用

方式 A（推荐，交互可控）：VS2015 打开解决方案 → 配置 `Debug` / 平台 `x86` → 目标“本地计算机” → 调试→开始调试。

方式 B（自动化）：用 UIA 操作 VS2015 菜单“调试 → 开始调试”。VS2015 的自动化细节（菜单/下拉/输出窗/模态框/瞬时错误）
见 `environment-and-build.md` 第 5 节。

应用启动后：

- 顶层窗口是 `ApplicationFrameWindow`，窗口标题通常是包清单里的 **DisplayName**（如“轻邮”）。
- 控件 `AutomationId` 来自 XAML `x:Name`（如 `EmailBox`、`PasswordBox`、`LoginButton`、`RemoveButton`、`FolderList`、`MessageList`）。
- 页面内文本/navigation 用 `Get-Texts` 断言；列表行文本来自 DataTemplate 中 `TextBlock` 的 `x:Bind` 结果。

调试器附加时首帧可能较慢（数十秒级别）；等待窗口出现（轮询而不是固定 sleep）。

---

## 4. DPI：必须先 `SetProcessDPIAware()`

这是 UIA 测试最常见的坑：

- 150% 缩放下，DPI-unaware 的 PowerShell 进程看到的屏幕是虚拟化的 1707×1067（物理 2560×1600），
  UIA 报告的坐标与 `SetCursorPos`/截图坐标不一致，导致**点击落到错误位置**、截图缺一块。
- 在进程加载 `System.Windows.Forms` / 使用 UIA 坐标 / 调用 `SetCursorPos` / `CopyFromScreen` **之前**调用一次：

```powershell
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class DpiHelper {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
}
"@
[DpiHelper]::SetProcessDPIAware() | Out-Null
```

- 调用后 UIA 坐标、鼠标坐标、截图坐标统一为物理像素；截图尺寸即物理分辨率。
- `scripts/ui-automation-helpers.ps1` 的 `Initialize-UiAutomation` 已经做了这件事；脚本必须保存为 **UTF-8 BOM**（含中文时）。

---

## 5. UIA 操作速查（Helper 见 `scripts/ui-automation-helpers.ps1`）

| 操作 | 模式 | 说明 |
|---|---|---|
| 找窗口 | 顶层 `ApplicationFrameWindow`，`Name` = 应用 DisplayName；或按进程找子 `Window` | UWP 窗口在桌面进程（ApplicationFrameHost）里，需要按 Name 或子元素进程匹配 |
| 文本输入/密码框 | `ValuePattern.SetValue` | `TextBox` 与 `PasswordBox` 都可用；改完触发 `TextChanged` |
| 复选/开关 | `TogglePattern.Toggle()` | 读 `ToggleState` |
| 下拉框选择 | `ExpandCollapsePattern.Expand` → 在窗口内找 `ListItem`（按 `Name`）→ `SelectionItemPattern.Select` → `Collapse` | 需要时滚动后再找；先读当前选择可用 `SelectionPattern`/`SelectionItemPattern.IsSelected` |
| 按钮 | `InvokePattern.Invoke` | 若被遮挡/禁用会抛异常：先确认页面状态 |
| 列表行（`ItemClickEnabled`） | **真实鼠标点击** | `SetForegroundWindow` → 取元素 `BoundingRectangle` 中心 → `SetCursorPos` → `mouse_event(LEFTDOWN/UP)`；首次点击可能只激活窗口，重试一次 |
| 文本断言 | 枚举 `ControlType.Text` 元素的 `Name` | 用于判断错误横幅、页面标题、列表内容、对话框内容 |
| 截图 | `Graphics.CopyFromScreen` | 保存到 `%TEMP%`，不要放仓库 |

经验：

- UWP 页面/列表加载是异步的：操作后轮询等待目标元素出现/消失（带超时，如 10–20 秒），不要用固定短 sleep 判失败。
- `ContentDialog` 打开时主页面控件可能仍可枚举但不可交互；在窗口中查找对话框文本/按钮名并点击。
- `ListView` 中一行有多个文本（主题/发件人/预览）时，`Click-Text` 定位到该行内任意一个文本元素再点其中心，通常能命中该行。
- 列表行虚拟化：只对当前可见的行做点击；需要滚动时用 `ScrollPattern` 或鼠标滚轮后再轮询。
- 调试器下首次登录/拉取较慢，给足超时；如果卡住，先看 VS 输出窗口是否有异常日志。

---

## 6. 建议覆盖的流程（邮箱类示例，按项目裁剪）

1. **首次启动**：无账户 → 第一屏是登录/账户页（不是空的主页），`RemoveButton` 不存在。
2. **预设**：输入邮箱域名（如 `someone@163.com`）→ 服务器自动填 `imap.163.com:993` / `smtp.163.com:465`；下拉切换 QQ → `imap.qq.com:993` / `smtp.qq.com:465`。
3. **手动配置 + 登录**：勾选手动配置，填 `127.0.0.1:14300` / `127.0.0.1:25250`、无加密、测试账号 → 保存/登录 → 进入收件箱。
4. **列表渲染**：5 封种子邮件；未读加粗+未读条、星标、已读变淡、头像、日期格式符合预期。
5. **打开邮件**：进入详情页，正文显示；自动标已读 → 返回列表后该行未读条消失、字体变淡。
6. **星标同步**：详情页取消星标 → 返回列表该行星标消失（以及反向）。
7. **回复**：详情页“回复” → 收件人/`Re:` 主题/带引用的正文预填 → 发送 → “发送成功”对话框 → 已发送文件夹出现该回复。
8. **新写+发送**：从列表页写邮件 → 填收件人/主题/正文 → 发送 → 已发送文件夹出现（列表刷新信号生效）。
9. **存草稿**：写一半 → 保存草稿 → 提示对话框 → 草稿箱出现。
10. **删除**：收件箱行 → 删除 → 确认“移到已删除” → 行消失 → 已删除文件夹出现 → 再次删除 → 确认“永久删除，无法恢复” → 列表空状态。
11. **错误路径**：错误密码登录 → 顶部/表单错误横幅包含服务器错误与授权码提示，应用不崩溃、可重试。
12. **移除账户**：账户页 → 移除 → 确认 → 表单清空；退出重开（即使假服务器已停）→ 第一屏是登录页、无残留账户/收件箱。
13. **重启后首屏**：停掉假服务器，关应用重开 → 第一屏正确且无错误弹窗（验证 `App.OnLaunched` 首屏路由）。

---

## 7. 清理（每次 UI 测试后必做）

- 在 UI 中移除测试账户（`移除已保存的账户` 并确认），避免 `LocalSettings`/`PasswordVault` 残留。
- 停止假服务器进程（`Stop-Process -Id <PID>`）。
- 停止 VS 调试（调试→停止调试），确认没有遗留的 UWP 应用进程。
- 如修改过源码：按第 8 节处理 VS 的外部修改重载；提交前跑 `ensure-utf8-bom.ps1 -Check`。
- 关闭所有打开的 `ContentDialog` 状态（它们随应用重启消失）。

---

## 8. 与 VS2015 编辑器的协作（重要）

- 用脚本编辑被 VS2015 打开的 `.cs`/`.xaml` 后，VS 会弹“文件在编辑器外被修改/有未保存更改”的 `#32770` 对话框（UIA 看不到）。
  用 Win32 `EnumWindows`+`EnumChildWindows`+`SendMessage(BM_CLICK)` 点 `全是(&A)`，或者**先停止调试并关闭文件再改**，改完让 VS 重新加载。
- 不要对编辑器 `SendKeys` 文本（会误输入字符）；菜单/下拉/按钮全部用 UIA 模式。
- 调试刚停止时 UIA 连续报错（`ElementNotAvailableException`、“无法识别的错误”、`ElementNotEnabledException`）是 VS 忙：
  等 3–6 秒重试。
- VS 的“输出”窗口（生成/调试）是判断是否部署成功、是否在等待调试器、有没有异常的第一手证据；切换 `显示输出来源:` 需要
  Expand → Select → SetFocus → `SendKeys "{ENTER}"`。

## 9. 不经过 VS2015 调试的本地 x86 运行配方（实测）

当只想验证一个已编译好的 x86 Debug 布局（例如 `PocketMail\bin\x86\Debug\`）时，可以不走 VS2015 IDE：

```powershell
# 1) 停掉旧进程并移除旧注册（旧注册可能指向过期的 AppX 布局）
Get-Process PocketMail -ErrorAction SilentlyContinue | Stop-Process -Force
Get-AppxPackage -Name 'PocketMail.Mail' | Remove-AppxPackage
# 2) 注册最新布局（AppxManifest.xml 所在目录即 InstallLocation）
Add-AppxPackage -Register 'C:\path\to\bin\x86\Debug\AppxManifest.xml'
# 3) 给包添加回环豁免，才能连 127.0.0.1 的假服务器（cmd 调用 + 小写包族名）
cmd /c "CheckNetIsolation.exe LoopbackExempt -a -n=pocketmail.mail_2n7kbm4x0d6ng"
# 4) 启动
Start-Process 'explorer.exe' 'shell:AppsFolder\PocketMail.Mail_2n7kbm4x0d6ng!App'
```

- 测试结束后清理：停止应用 → `Remove-AppxPackage` → `cmd /c "CheckNetIsolation.exe LoopbackExempt -d -n=pocketmail.mail_2n7kbm4x0d6ng"`（本地包被移除后应用本地数据也会清空）。只删回环豁免而不删包会留下旧账户数据，影响下次“首次启动”测试。
- 假服务器要先用 `dotnet build tests\ProtocolTests\ProtocolTests.csproj -c Release` 重新构建，再运行 `tests\ProtocolTests\bin\Release\net10.0\ProtocolTests.exe --serve ...`；`dotnet run --no-build` 可能仍跑旧二进制（新增命令行参数会“无效”）。
- 多账户联调：启动两个 `--serve` 实例（不同 IMAP/SMTP 端口与不同用户名/密码，参数顺序 `--serve [imapPort] [smtpPort] [user] [password]`）。
- UIA 注意：折叠的 SplitView 面板中的控件仍在 UIA 树里但 `IsOffscreen=true`，点击前先确认面板已展开（或检查目标 `IsOffscreen`）；`Get-Texts` 不包含 Edit/ComboBox 的值，读取输入框请用 `ValuePattern`/`Get-TextById`；每次点击前重新获取 `BoundingRectangle`。
- 状态回归教训：页面/ViewModel 在登录后重置并切换选中项时，只刷新列表集合不够，必须同时更新“当前模式/标题/选中账户/选中文件夹”等字段（例如统一走一个 `SetSelectionState`），否则会出现“聚合列表已显示但标题仍是收件箱、垃圾邮件开关不触发聚合刷新”这类 UI 状态不同步问题。
