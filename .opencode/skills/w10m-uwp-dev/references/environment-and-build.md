# 环境、工具链与构建（VS2015 + W10M）

## 1. 目标工具链（本工作流验证过的组合）

| 组件 | 路径 / 版本 | 说明 |
|---|---|---|
| Visual Studio 2015 Update 3 | `C:\Program Files (x86)\Microsoft Visual Studio 14.0\Common7\IDE\devenv.exe`（14.0.25420.1） | 必需；界面常见为中文 |
| MSBuild 14 | `C:\Program Files (x86)\MSBuild\14.0\Bin\MSBuild.exe` | ARM 构建/打包唯一可靠入口 |
| Windows 10 SDK | `%ProgramFiles(x86)%\Windows Kits\10\Include\10.0.14393.0` | 14393 是 W10M 目标；C++ winrt 头文件可用于核对 API |
| VS2015 XAML 目标 | `...\MSBuild\Microsoft\WindowsXaml\v14.0\Microsoft.Windows.UI.Xaml.CSharp.targets` | 缺失说明没装 UWP 工作负载 |
| UWP 工程模板 | `...\14.0\Common7\IDE\ProjectTemplates\CSharp\Windows Root\Windows UAP\2052\BlankApplication` | 模板自带 `UseVSHostingProcess=false`、`EnableDotNetNativeCompatibleProfile`、`Default.rd.xml`、`Package-managed.appxmanifest` 等 |
| NuGet 包（全局缓存） | `Microsoft.NETCore.UniversalWindowsPlatform 5.1.0`、`System.Text.Encoding.CodePages 4.0.0` | 与 VS2015 UWP 模板一致；离线也可构建 |

**注意**：`C:\Program Files (x86)\Microsoft Visual Studio 14.0` 很容易被忽略（`vswhere` 默认只列新版本）。先用 `scripts/probe-environment.ps1` 确认；不要因为 PATH 里只有 `dotnet`/MSBuild 18 就下结论“没有 VS2015”。

可选交叉检查工具（非交付目标）：VS2026 / MSBuild 18
（`C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe`）、.NET SDK 10。
它们只能在工程做成**双模式**时用于 x86/x64 的快速验证。

---

## 2. 模拟器与 Hyper-V 的结论（先看，省时间）

- Windows 11 **家庭版（Home）**没有 `Microsoft-Hyper-V-All`、没有 `vmms` 服务
  （`Win32_OptionalFeature` 里只有 `VirtualMachinePlatform=1`、`HypervisorPlatform=2`）。
- Windows 10 Mobile 模拟器（`EmulatorSetup.exe` / `xde.exe` / `Microsoft SDKs\Windows Kits\10\Emulation`）
  依赖 Hyper-V 平台，**家庭版无法运行**；即使 Hyper-V 可用，W10M 模拟器镜像也已停止分发且体积巨大。
- 结论：**不要安装/调试 W10M 模拟器**；用“本地 x86 目标 + 真机 Lumia”代替。
- 只有 Windows 专业版/企业版并且已装 Hyper-V 时，模拟器才是一个可选项；本 skill 的验证流程不依赖它。

---

## 3. 双模式 csproj 设计（核心）

同一个 `.csproj` 要同时被 VS2015（MSBuild 14 + `project.json` + SDK 14393）和现代
MSBuild（PackageReference + 更新的 SDK）接受。模板见 `templates/UwpApp.csproj.template`，要点：

```xml
<PropertyGroup>
  <!-- VS2015 = 14.0 用 14393；现代 MSBuild 用本机已装的 SDK 做交叉验证 -->
  <TargetPlatformVersion Condition="'$(VisualStudioVersion)' == '14.0'">10.0.14393.0</TargetPlatformVersion>
  <TargetPlatformVersion Condition="'$(VisualStudioVersion)' != '14.0'">10.0.26100.0</TargetPlatformVersion>
  <TargetPlatformMinVersion>10.0.10586.0</TargetPlatformMinVersion>
  <LangVersion>6</LangVersion>
  <EnableDotNetNativeCompatibleProfile>true</EnableDotNetNativeCompatibleProfile>
  <!-- 仅现代还原需要；必须包含 win10 -->
  <RuntimeIdentifiers>win10;win10-x86;win10-x64;win10-arm;win10-arm64</RuntimeIdentifiers>
</PropertyGroup>

<!-- VS2015 用 project.json（通过 None 包含，IDE 才会显示并还原） -->
<ItemGroup Condition="'$(VisualStudioVersion)' == '14.0'">
  <None Include="project.json" />
</ItemGroup>

<!-- 现代 MSBuild 用 PackageReference -->
<ItemGroup Condition="'$(VisualStudioVersion)' != '14.0'">
  <PackageReference Include="Microsoft.NETCore.UniversalWindowsPlatform" Version="5.1.0" />
  <PackageReference Include="System.Text.Encoding.CodePages" Version="4.0.0" />
</ItemGroup>
```

其它必需项：

- `ProjectTypeGuids` 使用 UWP 的 C# GUID（`{A5A43C5B-DE2A-4C0C-9213-0A381AF9435A};{FAE04EC0-...}`），`OutputType=AppContainerExe`，
  `WindowsXamlEnableOverview=true`，`DefaultLanguage=zh-CN`，`UseDotNetNativeToolchain` 按配置设置。
- **平台/输出路径**：四个平台 `x86`、`x64`、`ARM`、`ARM64`，各自 `OutputPath`（如 `bin\Debug\x86\`）、`PlatformTarget`。
- **.NET Native 开关**：
  - `Debug|x86`、`Debug|x64`：`UseDotNetNativeToolchain=false`（CoreCLR，本地调试快）
  - `Debug|ARM`、所有 `Release|*`：`UseDotNetNativeToolchain=true`（真机必需，规避 0xc0000135）
- **现代 MSBuild 额外属性**（仅 `VisualStudioVersion != 14.0`）：每个平台的 `RuntimeIdentifier`
  （`win10-x86` / `win10-x64` / `win10-arm`），否则 XAML 编译器/打包会报 RID 相关错误。
- **内容项**：`Properties\Default.rd.xml`（`Content` + `CopyToOutputDirectory=PreserveNewest`，否则 VS2015 报
  “缺少运行时指令(rd.xml)文件”）；`Assets\*.png`（`Content`）；两个语言的 `Strings\<lang>\Resources.resw`
  同时作为 `PRIResource`（否则 MakePRI 警告，见 pitfalls）；`Strings` 不进 `Content`。
- **`project.json`**（VS2015 / NuGet 3）：
  ```json
  {
    "dependencies": {
      "Microsoft.NETCore.UniversalWindowsPlatform": "5.1.0",
      "System.Text.Encoding.CodePages": "4.0.0"
    },
    "frameworks": { "uap10.0": {} },
    "runtimes": {
      "win10-arm": {}, "win10-arm-aot": {},
      "win10-x86": {}, "win10-x86-aot": {},
      "win10-x64": {}, "win10-x64-aot": {}
    }
  }
  ```
  `project.lock.json` 由 VS2015 还原生成（约 600 KB），**加入 `.gitignore`，不要提交**；但 CLI 构建前必须已存在，
  最省事的办法是先用 VS2015 打开一次解决方案（会自动还原）。
- `.gitignore` 至少包含：`bin/`、`obj/`、`AppPackages/`、`.vs/`、`packages/`、`project.lock.json`、`*.pfx`、`*.appxupload`。
- 源码编码：**UTF-8 with BOM**。用 `scripts/ensure-utf8-bom.ps1` 统一处理 `.cs/.xaml/.csproj/.xml/.appxmanifest/.json/.resw/.sln/.rd.xml/.ps1`。

---

## 4. 构建命令与结果解读

```powershell
# VS2015 MSBuild 14（脚本内部自动定位 MSBuild 14）
scripts\build-vs2015.ps1 -Project .\App\App.csproj -Configuration Debug -Platform x86
scripts\build-vs2015.ps1 -Project .\App\App.csproj -Configuration Debug -Platform ARM
# 可选：现代 MSBuild 交叉验证 x86
scripts\build-vs2015.ps1 -Project .\App\App.csproj -Configuration Debug -Platform x86 -Modern
```

直接用 MSBuild 的等价形式：

```powershell
& 'C:\Program Files (x86)\MSBuild\14.0\Bin\MSBuild.exe' .\App\App.csproj /nologo /v:m /p:Configuration=Debug /p:Platform=ARM
```

结果解读：

| 输出 | 含义 | 处理 |
|---|---|---|
| `error APPX0101: 需要为 ... 生成签名密钥` | CLI 构建执行到了打包，但没配签名证书 | **CLI 预期行为**；IDE 部署用 layout 注册不需要证书。不要让脚本把它当失败 |
| 增量构建时 `MakeAppx : error : The mapping file can't be parsed` / `PackageLayout\entrypoint\App.exe` 找不到（`0x80070003`） | 已编译成功，但 `obj\...\PackageLayout` 残留（常见于 VS2015 同时开着解决方案时直接 Build） | 不是代码错误：加 `-Rebuild` 重跑（脚本会提示）。自动化验证优先用 `-Rebuild` |
| `warning APPX4001: AppxBundlePlatforms 未显式设置` | 未指定 bundle 平台 | 可忽略 |
| `error MSB... project.lock.json ...` / 缺包 | 未还原 | 用 VS2015 打开解决方案还原，或确认 NuGet 缓存有 UWP 5.1.0 / CodePages 4.0.0 |
| `error CS1061 ... CloseButtonText` | 用了 14393 没有的 API | 查 `Include\10.0.14393.0\winrt\*.h`，改用 14393 等价 API（如 `PrimaryButtonText`） |
| `warning PRI...` / “Resources found for language(s) 'zh-cn' but no resources found for default language(s): 'en-US'” | resw 语言不齐 | 补齐 `Strings\zh-CN\Resources.resw` 与 `Strings\en-US\Resources.resw`，且都作为 `PRIResource` |
| `缺少运行时指令(rd.xml)文件` | rd.xml 未包含 | 加入 `Content` 项 |
| 现代 MSBuild `Debug|ARM` 打包失败（目标 SDK > 22621） | 新打包工具不支持这么新的 SDK 打 ARM 旧包 | 正常；ARM 只用 VS2015 构建/部署 |
| `0 warning(s) 0 error(s)` | 现代 x86/x64 构建通过 | 记录为交叉验证 |

耗时参考：VS2015 `Debug|ARM`（.NET Native）首次构建/部署约 1–2 分钟；`Debug|x86` 明显更快。

---

## 5. VS2015 IDE 操作与 UIA 自动化（中文界面）

部署到本地计算机或真机需要 IDE（或带调试器循环的 `devenv /debugexe`）。如果必须自动化：

- 配置/平台下拉框：`解决方案配置`（Debug/Release）、`解决方案平台`（x86/x64/ARM/ARM64）。
  通过 UIA `ExpandCollapsePattern.Expand` → 子项 `SelectionItemPattern.Select` → `Collapse` 即可，**不需要按回车**。
- 调试菜单：菜单栏顶层 `MenuItem` 名称 `调试`，展开后子项 `开始调试`（F5）、`停止调试`（Shift+F5），用 `InvokePattern`。
- 输出窗口：菜单 `视图` → `输出`。`显示输出来源:` 是 ComboBox，包含
  `常规 / 调试 / 生成 / 生成顺序 / 源代码管理 - Git` 等；切换时 `Expand` → 找到对应 ListItem →
  `SelectionItemPattern.Select` → `SetFocus` → `SendKeys "{ENTER}"`（仅 Select 可能不提交）。面板文本可用
  `WpfTextView` 的 `TextPattern` 读取。
- “生成” 输出里能看到 `MakePRI`、部署与 `APPX0101` 等完整日志，是判断构建结果的第一手证据。

### VS2015 模态对话框

VS2015 的模态对话框是 Win32 `#32770` 窗口，**不是 UIA 树的子节点**，`AutomationElement.RootElement.FindFirst` 找不到。
用 Win32 枚举：

```powershell
# 伪代码：按进程 PID 枚举顶层窗口 → 找到 #32770 → EnumChildWindows → 找按钮文本含目标字样 → SendMessage(h, BM_CLICK=0x00F5, 0, 0)
```

已知场景：文件在 VS 打开期间被外部修改（例如 BOM 脚本重写、其它进程保存），会弹
“该文件在此编辑器中具有未保存的更改，并已从外部更改。是否重新加载它?”（按钮：`是(&Y)/全是(&A)/否(&N)/全否(&L)`）。
在自动化改完源码后，选 `全是(&A)` 重新加载。更根本的避免方式：**改文件前先停止调试/关闭该文件，改完再让 VS 重新加载**。

### 经验性注意事项

- 调试停止后 VS 会忙几秒，UIA 可能抛 `ElementNotAvailableException`、“无法识别的错误”、`ElementNotEnabledException`、COMException：
  等 3–6 秒重试，不要立刻判失败。
- **不要在编辑器里用 `SendKeys` 发送普通按键/文本**：曾把多余换行输入进 `App.xaml.cs`。优先用 UIA 菜单/按钮/模式，
  必要时用 Win32 按钮消息处理对话框。
- 中文文本（脚本里的中文字面量、按窗口名查找如“轻邮”）在 Windows PowerShell 5.1 里要求 `.ps1` 文件是 **UTF-8 带 BOM**；
  否则中文字符串被当 GBK 读取，按钮名匹配全部失败。`ui-automation-helpers.ps1` 本身也需 BOM。
- 停止调试后应用可能仍驻留；下一次 F5 会先正常终止旧实例，属正常现象。清理可用 UI 或 Device Portal 的 taskmanager DELETE。
- 如果 VS2015 一直卡在“正在运行”且手机无画面但进程存活（例如 .NET Native 调试附加慢），先等待 30 秒以上再判断；
  正常启动（不带调试器）用 Phase 7 的 Portal 流程单独验证。

---

## 6. 真机（Lumia）事实与部署要点

- 参考测试机：Lumia 950（RM-1104，ARM32），Windows 10 Mobile **15254.603**，语言 zh-Hans-CN，设备族 `Windows.Mobile`。
- 开发者模式 + 设备发现 + Device Portal 打开；USB 连接后 `IpOverUsbSvc` 监听 `127.0.0.1:10080`
  （HTTP 307 → `https://127.0.0.1:10443`，不同系统组件端口不同）。
- VS2015 目标选设备/ARM 部署；`Debug|ARM` 必须已切到 .NET Native（否则 0xc0000135）。
- 手机 Wi-Fi 的 IP 用设备 Portal 或路由器查（本机实测 `192.168.1.50`，以现场为准）；Portal 地址 `https://<phone-ip>`，
  自签证书，用 `curl -k`。
- **不要长时间点亮屏幕**（AMOLED 烧屏）；Portal 配对后不依赖屏幕常亮。
- 手机型号/OS 版本以 `GET /api/os/info` 与 `/api/os/devicefamily` 的实时返回为准，不要写死在代码/报告里。
