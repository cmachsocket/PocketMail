# 验证清单与完成定义（DoD）

“完成”= 下列每一项都有明确结论（通过 / 不适用 / 未做+原因），而不是只看“代码写完了”。

## 1. 完成定义（按目标逐项核对）

### A. 源码与工程卫生
- [ ] 所有 `.cs/.xaml/.csproj/.xml/.appxmanifest/.json/.resw/.sln/.ps1` 为 UTF-8 with BOM（`scripts/ensure-utf8-bom.ps1 -Check` 通过）
- [ ] `<LangVersion>6</LangVersion>`，无 C# 7+ 语法
- [ ] `Package.appxmanifest` 同时声明 `Windows.Universal` 与 `Windows.Mobile`，`MinVersion=10.0.10586.0`，`MaxVersionTested=10.0.14393.0`，含 `internetClient`
- [ ] `Strings\zh-CN\Resources.resw` 与 `Strings\en-US\Resources.resw` 都在，均被 `PRIResource` 包含
- [ ] `Properties\Default.rd.xml` 被 `Content` 包含
- [ ] `.gitignore` 覆盖 `bin/ obj/ AppPackages/ .vs/ packages/ project.lock.json *.pfx`
- [ ] 仓库内不包含测试账号/密码、cookie jar、截图、临时日志

### B. 构建
- [ ] 纯逻辑/协议测试通过（记录断言数与失败数）
- [ ] VS2015（MSBuild 14）`Debug|x86` 编译通过（除 APPX0101/APPX4001 外无 error）
- [ ] VS2015（MSBuild 14）`Debug|ARM` 编译通过（.NET Native，无 rd.xml 警告）
- [ ] （可选）现代 MSBuild `Debug|x86`、`Debug|x64` 0 error 0 warning（仅交叉验证）

### C. 逻辑与契约
- [ ] 协议/解析/状态机测试覆盖：认证失败、分页、UID 操作、标记/移动/删除、发送、编码/头解析、TLS 等（按项目）
- [ ] 假服务器可独立启动（`--serve`）并提供稳定种子数据
- [ ] 错误路径有用户可读文案（不是异常堆栈）

### D. 本地 x86 真实 UI（UIA，假服务器）
- [ ] 无账户首屏 = 登录/设置页（不是主界面）
- [ ] 预设/手动配置 → 登录成功 → 列表渲染正确（未读/星标/已读/日期等）
- [ ] 打开详情、已读回写、星标切换与列表同步
- [ ] 回复/新写/发送 → 已发送；存草稿 → 草稿箱
- [ ] 删除 → 已删除 → 永久删除 → 空状态
- [ ] 错误密码 → 可读错误提示；可重试
- [ ] 移除账户 → 表单清空；停服务器重启 → 首屏为登录页且无残留
- [ ] 测试后已清理：账户、假服务器进程、调试会话、截图只在 `%TEMP%`

### E. 真机（有 Lumia 时）
- [ ] VS2015 `Debug|ARM` 部署成功，调试会话不出现 `0xc0000135`
- [ ] 用户/调试器确认首屏正确（不要求长时间亮屏）
- [ ] Device Portal 配对成功（用当时 PIN）
- [ ] `packages` 中能找到应用，记录 `PackageFullName`、`PackageRelativeId`
- [ ] Portal `taskmanager` 正常启动 → 进程存活 ≥ 15–20 秒（记录 PID、工作集）
- [ ] `/api/debug/dump/usermode/dumps` 的 `CrashDumps` 为空
- [ ] Portal `DELETE ...&forcestop=true` 后进程消失
- [ ] 真机未验证的项目（真实邮箱服务商 TLS 登录、文件选择器、硬件返回键、通知等）明确列出

## 2. 证据矩阵（什么结论需要什么证据）

| 结论 | 所需最低证据 | 不足以支撑该结论的材料 |
|---|---|---|
| “VS2015 可编译” | MSBuild 14 输出（Debug\|x86、Debug\|ARM 各一次） | 现代 MSBuild / dotnet build 成功 |
| “14393 API 兼容” | VS2015 编译通过 + 14393 winrt 头文件核对 | 只有 26100 SDK 编译通过 |
| “核心逻辑正确” | 协议/逻辑测试通过输出（断言数、0 failed） | 只读过代码 |
| “UI 流程可用” | 真实 UWP 应用（x86）上 UIA 逐步通过 + 重启验证 | 单元测试通过、仅编译通过 |
| “可在 W10M 真机运行” | 真机部署成功 + Portal 正常启动后进程存活 + 无崩溃转储 | 只有 ARM 编译通过 |
| “首屏正确” | 本地重启实际看到首屏 / 真机用户确认 | 代码里写了路由 |
| “模拟器不可用” | Windows 版本 + Hyper-V 服务/功能检查结果 | 没试就说不行 |

## 3. 最终报告必含段落

1. **结果**：做了什么，代码/文件位置。
2. **验证矩阵**：上面每一行“结论 → 证据（命令输出摘要、PID/存活秒数、断言数）”。
3. **未验证 / 已知限制**：逐条列明，不写“应该没问题”。
4. **环境**：VS2015 版本、MSBuild 14、SDK 14393、UWP 5.1.0、测试机 OS、真机型号与 OS 版本。
5. **清理状态**：测试账号已移除、后台进程已停止、调试会话已停、`git status` 干净。

## 4. 措辞红线

- 没在真机跑过 → 不写“真机验证通过”；写“ARM 编译通过，真机未验证（原因）”。
- 没在 14393 编译过 → 不写“兼容 VS2015/14393”。
- UI 只做了静态检查 → 不写“界面正常”。
- Portal 只能证明进程级 → 不写“真机界面流程通过”。
- 用户口头反馈需标注来源（“用户确认首屏已进入”）。
