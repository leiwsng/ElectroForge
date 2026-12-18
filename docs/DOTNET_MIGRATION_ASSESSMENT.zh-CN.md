# .NET Framework 4.8.1 → .NET 8/10 迁移止损点评估报告

评估日期：2026-12-16（基于当前仓库实际代码扫描，非拍脑袋估算）

## 1. 当前代码库规模与依赖盘点

| 维度 | 当前实测数据 | 迁移难度 |
| --- | --- | --- |
| Git 提交数 | 23 commits | 极低（历史包袱小） |
| 源码规模 | 94 个 C# 文件，约 **42,565 行**（`Core`: 53 文件 / 20,737 行；`Desktop`: 40 文件 / 20,943 行；`Cli`: 1 文件 / 885 行） | 中等偏轻 |
| 编译方式 | `build.ps1` 直接调用系统 `csc.exe`（无 `.csproj` / NuGet restore） | 改为 SDK-style `.csproj` 反而大幅简化 |
| `System.Windows.Forms` | 37 文件 / 78 处引用 | `.NET 8/10` 原生支持 (`net8.0-windows` + `<UseWindowsForms>true</UseWindowsForms>`) |
| WPF / `ElementHost` / `HelixToolkit.Wpf` | 4 文件 / 4 处 `ElementHost`（`Forge3DView.cs`, `Preview3D.cs`） | `.NET 8/10` 原生支持 `<UseWPF>true</UseWPF>`；`HelixToolkit.Wpf 2.27.3` 包内含 `net6.0-windows` / 现代版本支持 `net8.0-windows` |
| `JavaScriptSerializer` (`System.Web.Extensions`) | **仅 3 个文件 / 6 处**（`ModelProviders.cs`, `BlockAgent.cs`, `ProjectAgent.cs`） | 需替换为 `System.Text.Json`（**最大必须改动点，但集中度极高**，约 0.5–1 人日） |
| `Microsoft.VisualBasic` | **仅 3 个文件 / 3 处**（`TextFieldParser` CSV 读取与 1 处 `Interaction.InputBox`） | 替换为轻量 CSV 解析器 + WinForms 模态输入框（约 0.25 人日） |
| `DataContractJsonSerializer` | 1 个文件 / 3 处（`Json` helper） | `.NET 8/10` 原生保留，零改动兼容 |
| `DllImport` P/Invoke | 3 个文件 / 11 处（`MuJoCoRuntime.cs` 加载 `mujoco.dll`、`Theme.cs` DWM 暗色标题栏） | `.NET 8/10` 完全兼容；还可改为 `NativeLibrary.Load` 进一步提升健壮性 |
| `HttpWebRequest` / `WebRequest` | 2 个文件 / 2 处（`ModelProviders.cs` 等） | 仍可编译运行，建议顺手迁至 `HttpClient`（支持异步/TLS 1.3 更稳） |

## 2. 留在 .NET Framework 4.8.1 vs 迁移 .NET 8/10 的收益与代价

| 维度 | 维持 .NET Framework 4.8.1 | 迁移到 .NET 8 LTS（或 .NET 10 LTS） |
| --- | --- | --- |
| 零依赖开箱体验 | Windows 10/11 系统自带，exe 体积小（~1 MB） | 需随便携包自包含裁剪运行时（`--self-contained`，+40–65 MB）或要求安装 Desktop Runtime |
| 物理/耦合/渲染性能 | JIT 较旧，无 `Span<T>`/`Vector<T>`/SIMD 现代优化 | Tiered PGO + SIMD + 更低 GC 停顿；高零件数 3D 耦合与 2D 大波形渲染可提速 20–40% |
| 高 DPI / PerMonitorV2 | WinForms 4.8.1 混合 WPF `ElementHost` 在多屏缩放偶发模糊 | .NET 8/10 WinForms PerMonitorV2 与暗色模式生态显著改善 |
| AI / MCP / 插件生态 | 现代 NuGet 包（`System.Text.Json`、官方 OpenAI/MCP SDK）陆续放弃 `net48` | 一等生态支持，且可直接引入 C# 12/13 语法与 `dotnet test` / GitHub Actions 标准流水线 |
| 本机开发构建门槛 | 无需安装 .NET SDK（仅靠系统自带 `csc.exe`） | 开发者需要安装 .NET 8/10 SDK（注意：当前开发机 `dotnet --list-sdks` 未安装现代 SDK，仅装了运行时宿主） |

## 3. 工程止损点建议（结论）

**建议采用“两步止损策略”，不要现在一刀切重写，也不要拖到 10 万行后再动：**

1. **止损线**：当 `src/Core` 超过 **30,000 行** 或准备引入 **in-process `ngspice.dll` + 现代硬件加速 3D 渲染（Silk.NET / Diligent / HelixToolkit.SharpDX）** 之前，必须完成迁移。
2. **推荐迁移路径（总成本约 2–3 人日，风险极低）**：
   - **第 1 阶段（0.5 天，零破坏）**：将 `src/Core` 中 6 处 `JavaScriptSerializer` 与 3 处 `Microsoft.VisualBasic` 封装/替换，使 `ElectroForge.Core` 成为纯标准代码，同时兼容 `net481` 与 `net8.0` 双目标编译（multi-targeting）。
   - **第 2 阶段（1.5 天）**：新增 `ElectroForge.sln` 与 SDK-style `.csproj`（`net8.0-windows` / `net10.0-windows`，`<UseWindowsForms>true</UseWindowsForms>` + `<UseWPF>true</UseWPF>`），保留 `build.ps1` 过渡一版，跑通全量 `Verify.exe` + `--ui-smoke` + MCP + 便携包验收。
   - **第 3 阶段（0.5 天）**：在 GitHub Release 中以 `win-x64` 自包含便携包（无需用户装运行时）发布，正式告别 `.NET Framework 4.8.1`。

> **当前进展更新（2026-12-18）**：
> - ✅ **第 1 阶段已完成**：已全面移除 `System.Web.Extensions`（`JavaScriptSerializer` → 零依赖 RFC-8259 `MiniJson`）与 `Microsoft.VisualBasic`（`TextFieldParser` → RFC-4180 `CsvReader`，`Interaction.InputBox` → 暗色主题 WinForms 对话框）；`build.ps1` 已彻底移除这两个程序集引用。
> - ✅ **第 2 阶段脚手架已完成**：已新增 `ElectroForge.sln` 与 SDK-style 多目标项目文件（`src/Core/ElectroForge.Core.csproj` 面向 `net8.0;net481`，`src/Cli/ElectroForge.Cli.csproj` 与 `src/Desktop/ElectroForge.Desktop.csproj` 面向 `net8.0-windows;net481`），并配置 `.github/workflows/dotnet8-ci.yml` 自动验证 `.NET 8` 编译。
> - 🔜 **第 3 阶段（发布切换）**：在安装 .NET 8/10 SDK 的环境或 GitHub Actions 中直接运行 `dotnet publish -c Release -f net8.0-windows -r win-x64 --self-contained`，即可发布完全脱离 `.NET Framework 4.8.1` 的现代原生便携包；`build.ps1` 仍保留作为零 SDK 本机极速编译路径。
