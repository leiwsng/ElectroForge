# ElectroForge

ElectroForge v0.1 是独立开发的简体中文 Windows 电路工作台。桌面、命令行和 MCP 共用 ElectroForge 工程模型，使用本地 ngspice 47 计算直流工作点、瞬态波形和直流电压扫描。

## 打开程序

在完整发布目录双击 `ElectroForge.exe`。从仓库运行时，程序位于 `outputs/ElectroForge-v0.1/`。保留整个目录，程序依赖其中的 DLL、`solver` 和 `examples`。已在 Windows x64 和 .NET Framework 4.8.1 上验收。桌面运行无需 Node.js、账号或联网。

- 从左侧元件库双击放置元件。在原理图拖动元件吸附到网格，拖动端子或依次点击两个端子可合并网络。右键点击端子可断开，右键点击符号可翻转，双击元件可编辑参数。`0` 为参考地，以地符号标记。
- 按 **F5** 仿真，或打开 **实时** 在停止编辑约 350 ms 后重算。Ctrl+点击原理图端子可以查看对应信号。进入 **工具 → 设置直流扫描** 可选择电源和范围。波形支持叠加一条同单位信号，移动鼠标可查看采样点数值，结果可导出 CSV。
- 用 **保存** 记录布局、参数、端口、环境和本地资料引用。覆盖保存时保留上一版 `.efproj.bak`。在 **工具 → 恢复上次保存的版本** 选择原工程或备份，再另存恢复的工程。备份以成功保存为单位。
- 在 **工具** 导入 SPICE 子集、关联照片或固件、预览 OBJ/STL、封装设备和加载本地插件。继续保留关联文件，工程只保存资料路径。照片可预览，固件作为资料引用。

## AI 工程助手

点击顶部 **AI 工程助手** 或按 **Ctrl+K**。**检查与仿真** 和 **测量诊断** 可离线操作当前工程，结果直接出现在工作台。自由任务使用 **模型设置** 中配置的 OpenAI 兼容 Chat Completions 接口。以当前分压工程试用时，可以输入“调整 R2，使 5 V 分压电路在直流工作点输出约 3.3 V，并验证”。

执行过程中可查看读取、编辑、校验和实际求解记录。助手能添加、移除、放置和连接元件，改变参数或环境，运行故障诊断和生成网表。修改先写入当前工程的草稿。可手动应用，或启用 **仿真通过后自动应用**。应用后继续用 **Ctrl+S** 保存，后续编辑前可通过 **工具 → 撤销 AI 修改** 撤回这次应用。通用 Agent 已使用本机模拟模型接口验证，真实外部模型服务未实测。

## 三个随包示例

通过顶部 **示例 → 载入示例** 打开，或直接打开 `examples` 内对应的 `.efproj`。通过 **模型与求解说明** 查看电路模型范围。

| 示例 | 运行方法与验收值 |
| --- | --- |
| 5 V 感光灯 · `light.efproj` | **工具 → Agent 自动设计感光灯 → 设计并验证** 可重跑离线流程。实际求解将串联电阻从 47 Ω 调为 220 Ω，暗态 5 lx 为 12.793 mA，亮态 10,000 lx 约 3.62 nA。原始迭代见 `light-report.json`。 |
| 温控风扇 · `fan.efproj` | 在元件参数改环境温度，运行直流工作点。在 20 °C 与 40 °C 时，`v(fan)` 分别约 0 V 和 11.85185 V。模型是 30 °C 阈值开关和 20 Ω 等效负载，输出表示供电状态。 |
| 5 V 低压分压监测 · `fault.efproj` | 打开 **测量与诊断 → 诊断**。工程关联同目录的合成 `monitor.csv`，也可用 **导入 CSV** 手动重选。正常基准为 2.5 V，数据给出 1.01 V、容差 0.02 V。R1×4 与 R2×0.25 并列为 0.35355，需要更多观测区分。拖动横向分隔条可以扩大诊断区。 |

## 从其他程序运行

在发布目录运行下列命令。第一条可重现感光灯工程和报告，第二条返回实际求解的 JSON，第三条返回正常基准、排序和每条测量的残差。

```powershell
./tools/ElectroForge.Cli.exe design-light ./light-reproduced.efproj | Set-Content -Encoding UTF8 ./light-reproduced.json
./tools/ElectroForge.Cli.exe simulate ./examples/fan.efproj op
./tools/ElectroForge.Cli.exe diagnose ./examples/fault.efproj ./examples/monitor.csv
```

可选的 MCP 需要 Node.js 20+。在发布目录执行 `npm.cmd --prefix tools/mcp ci` 安装锁定依赖。MCP 客户端以 `node` 启动 `tools/mcp/server.mjs`，参数为服务器脚本绝对路径和允许读取及创建工程的目录绝对路径。标准输入输出由 MCP 客户端管理。工具清单、独立 C# 示例和插件编译命令见 [插件与宿主 API](docs/PLUGIN_API.md)。

## 从源码构建

解压官方 ngspice 47 Windows x64 压缩包，将其中的 `Spice64` 目录传给构建脚本。构建会运行数值、存储、插件和三个成品示例的回归。 [ngspice 47 官方发布](https://sourceforge.net/projects/ngspice/files/ng-spice-rework/47/)

```powershell
./build.ps1 -NgspiceRoot '实际解压路径/Spice64'
npm.cmd --prefix mcp ci
npm.cmd --prefix mcp test
node tests/mock-model.mjs
```

更多资料见 [架构与格式](docs/ARCHITECTURE.md)、[上游调查](docs/UPSTREAM_RESEARCH.md)、[首版范围与路线图](docs/ROADMAP.md) 和 [第三方许可](THIRD_PARTY_NOTICES.md)。
