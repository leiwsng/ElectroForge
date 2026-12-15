# 插件 SDK 与外部宿主

## 公开设备包索引 v1

发布者可在任意静态 HTTPS 站点托管 `.efdevice` 和索引文件。索引 JSON 包含 `schemaVersion: 1` 和 `entries`。每项填写 `id`、`name`、`url` 和设备包的十六进制 `sha256`。对 JSON 原始字节生成 RSA PKCS#1 v1.5 SHA-256 签名，将原始签名保存为同名 `.sig`，公钥证书保存为 DER `.cer`。通过独立渠道交付 DER 证书的 SHA-256 指纹。

在 **插件管理中心 → 验证发布索引** 选择 JSON 并输入固定指纹，随后校验下载好的设备包。CLI 提供 `plugin-index <json> <sig> <cer> <指纹>` 和 `plugin-device <json> <sig> <cer> <指纹> <条目ID> <本地设备包>`。索引验证检查身份固定、签名和包哈希。索引安装路径仅解析设备数据。当前本地 DLL 贡献仍在桌面进程内执行，只适用于受信任代码。官方在线目录和 DLL 系统级隔离尚未提供。

## 插件 API 1

SDK 为 `ElectroForge.Core.dll`。面向 Windows x64 .NET Framework，已在 4.8.1 验收。实现 `IElectroForgePlugin` 的公开无参类型，提供稳定的 `Id` 和 `ApiVersion = 1`，由 `Register(IPluginHost host)` 注册贡献。同一 DLL 支持一个入口实现。名称以 `插件 ID:贡献名称` 对外显示。

| 注册 | 接口形状与工作台调用方式 |
| --- | --- |
| `Device` | `Func<DeviceDefinition>`，生成规范设备，在工作台映射端口并放置。 |
| `Solver` | `Func<ISolver>`，选择后用于桌面和 Agent 的仿真及诊断。输入工程和 `op`、`tran`、`dc` 或 `ac`，输出 `Simulation`。插件应明确拒绝其不支持的分析。 |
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
| `resolve_nets` | 返回原理图各端子在当前连接关系下的实际网络名。 |
| `place_ground`、`connect_wire`、`branch_wire`、`remove_wire`、`disconnect_terminal`、`remove_schematic_item` | 放置 GND、连接端子、添加分支接点、删除导线、断开端子和带线删除元件。 |
| `list_modules`、`place_module`、`bind_module_port`、`assemble_thermal_fan` | 查询已注册模块、按定义 ID 放置和绑定端口，或直接离线组装并实测风扇。 |
| `assemble_motor_fan` | 在新工程中组装阶跃电源、温控开关和风扇电机，返回 20 °C 与 40 °C 的瞬态转速、电流与转矩验收读数。用 `simulate` 的 `tran` 重跑完整轨迹。 |
| `assemble_linear_drive` | 传入 `conveyor_drive` 或 `hoist_drive`，组装新工程并返回 2 秒时的位移、速度与电流。可用 `set_parameter` 对展开位号 `X_U2_1` 设置负载千克，再运行 `tran`。 |
| `simulate` | 返回真实 ngspice 信号、单位、采样点与模型提示。`ac` 返回 `frequencyHz` 和各信号的幅值 `values`、实部 `real` 与虚部 `imaginary`。 |
| `sweep_parameter` / `sweep_temperature` | 指定 `start`、`stop`、`step` 逐点计算直流工作点。参数扫描另外传入顶层元件 `part`，温度使用摄氏度。失败点保留 `error`。 |
| `read_oscilloscope`、`read_multimeter` | 返回双通道瞬态波形和时间游标，或直流电压、差分电压及支路电流。结果包含分析类型、环境、单位和求解器。 |
| `inject_fault`、`diagnose` | 单电阻故障注入和基于 CSV 的候选排序。 |
| `export_spice` | 输出网表到新文件。 |
| `blender_status`、`blender_render`、`blender_model` | 可选 Blender 后端状态查询、独立建模渲染导出，以及替换 3D 装配零件外观并回传 `preview.png` 与 `model.efproj`（详见 [Blender 建模后端](BLENDER_BACKEND.zh-CN.md)）。 |

工程与 CSV 参数使用相对于配置目录的路径。服务校验解析后的路径。写入工具以 `project` 为输入，以未占用的 `output` 为输出，每次生成一份可在桌面打开的工程。外部 Agent 可将上一步输出用于下一步，源工程始终可复核。MCP 运行时独立于桌面和内置模型配置。

支持 stdio 的客户端可以使用以下启动配置，将示例路径替换为本机的实际路径。

```json
{
  "mcpServers": {
    "electroforge": {
      "command": "node",
      "args": ["C:/ElectroForge/tools/mcp/server.mjs", "C:/ElectroForgeProjects"]
    }
  }
}
```

- `connect_wire` 的 `from` 和 `to` 各包含元件、模块或 GND 的 `id` 与从 0 开始的 `pin`。普通元件的 pin 0 为正端，pin 1 为负端。模块按定义中的端口顺序编号，GND 使用 pin 0。省略 `add_part` 的网络参数会创建独立的未接端子。
- 先调用 `resolve_nets` 取得求解后的网络名，再调用仪器。示波器参数示例为 `{"project":"rc.efproj","channelA":{"positive":"vin"},"channelB":{"positive":"out"},"timeSeconds":0.001,"includeWaveforms":true}`。每路可指定 `reference`。温度和光照覆盖值仅用于本次测量。万用表可用 `{"project":"divider.efproj","probe":{"kind":"current","target":"R1"}}` 读取安培值。
- `list_modules` 返回内置定义及当前工程已包含的定义，`place_module` 以其 ID 选择设备。两者都可传入项目目录内已明确选择的 `deviceFile`，加载一份 `.efdevice` 定义。工具产生的工程可在桌面继续接线和测量。
