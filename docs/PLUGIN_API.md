# 插件 SDK 与外部宿主

## 插件 API 1

SDK 为 `ElectroForge.Core.dll`。面向 Windows x64 .NET Framework，已在 4.8.1 验收。实现 `IElectroForgePlugin` 的公开无参类型，提供稳定的 `Id` 和 `ApiVersion = 1`，由 `Register(IPluginHost host)` 注册贡献。同一 DLL 支持一个入口实现。名称以 `插件 ID:贡献名称` 对外显示。

| 注册 | 接口形状与工作台调用方式 |
| --- | --- |
| `Device` | `Func<DeviceDefinition>`，生成规范设备，在工作台映射端口并放置。 |
| `Solver` | `Func<ISolver>`，选择后用于桌面和 Agent 的仿真及诊断。输入工程和 `op`、`tran` 或 `dc`，输出 `Simulation`。插件应明确拒绝其不支持的分析。 |
| `Environment` | `Func<Conditions, Conditions>`，变换当前光照和温度，校验后应用。 |
| `AgentTool` | `Func<Project, string, string>`，在工作台用当前工程快照与输入 JSON 调用，回传文本。 |
| `Format` | `IProjectFormat.Open/Save`，从 UI 执行导入或导出。 |
| `View` | `Func<Project, PluginView>`，以表项和可选曲线接入工作台。 |

从 **工具 → 加载本地插件** 选择 DLL，再到 **使用插件贡献** 选择类型与名称。**禁用插件** 本次运行内清除该插件的注册与求解器选择。程序集由 .NET Framework 留在当前进程，重启工作台即可释放。DLL 具有宿主进程权限，请仅加载信任的本机插件。桌面内插件工具可手动调用，MCP 默认载入自己的内置工具集。

在发布目录中，可只用 SDK 和示例源码在独立目录编译插件。

```powershell
$compiler = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $compiler /nologo /target:library /platform:x64 /codepage:65001 /r:sdk\ElectroForge.Core.dll /out:Workshop.Local.dll sdk\Workshop.cs
./tools/ElectroForge.Cli.exe plugin ./Workshop.Local.dll solver
```

## C# 宿主与 MCP

`ProjectStore` 读写工程，`Devices` 导入或放置封装，`EngineeringSession` 提供读取、校验、修改、仿真、取最近结果和导出。`Apply` 校验期望修订号，然后提交一条操作，成功修改后清除旧结果。可注入自己的 `ISolver`。外部宿主示例只引用 Core DLL，并把求解器路径作为参数。

```powershell
$compiler = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $compiler /nologo /platform:x64 /r:sdk\ElectroForge.Core.dll /out:sdk\Simulate.exe sdk\Simulate.cs
./sdk/Simulate.exe ./examples/light.efproj ./solver/bin/ngspice_con.exe
```

MCP 0.1.0 通过标准输入输出向客户端提供如下工具。安装和启动方式见 [README](../README.md)。

| 工具 | 功能 |
| --- | --- |
| `read_project`、`validate_project` | 读取完整工程，或校验求解所需的拓扑与参数。 |
| `add_part`、`connect_ports`、`set_parameter` | 放置元件、设置两个端子的网络名以及编辑 SI 值，结果写入新工程文件。 |
| `simulate` | 返回真实 ngspice 信号、单位、采样点与模型提示。 |
| `inject_fault`、`diagnose` | 单电阻故障注入和基于 CSV 的候选排序。 |
| `export_spice` | 输出网表到新文件。 |

工程与 CSV 参数使用相对于配置目录的路径。服务校验解析后的路径，新增文件要求使用未占用的文件名。API 不要求加载桌面。命令行和 MCP 的机器输出为 UTF-8 JSON，校验命令返回状态与描述。
