# ElectroForge

> **[简体中文](README.md) · [English](README_EN.md)**

**ElectroForge** 是开源、离线优先、AI 原生的 Windows **2D 电路仿真工作台与 3D 机电联合仿真沙盒**。

2D 原理图工作台（真实 **ngspice 47 / 进程内 `libngspice` DLL**）与 3D 机电装配沙盒（真实 **MuJoCo 4.1.0**）作为**并列双核心**共用同一工程模型与机电耦合契约：只做电路时无需 3D 运行库即可完成绘制、60 FPS 实时调参、虚拟仪器测量与交付；做机电系统时可直接在 3D 拼装、接线、编写控制闭环（PWM / PID / 脚本状态机）、造场试跑，并与 2D 电气遥测实时双向联动。

[离线中文使用指南 (docs/guide.html)](docs/guide.html) · [完整操作与快捷键手册](docs/SHORTCUTS_AND_MANUAL.zh-CN.md) · [联合仿真性能实测报告](docs/PERFORMANCE_BENCHMARKS.zh-CN.md) · [.NET 8/10 迁移评估](docs/DOTNET_MIGRATION_ASSESSMENT.zh-CN.md) · [长期路线图](ROADMAP.md)

---

## 30 秒开箱体验（无需命令行 / 无需安装环境）

面向学生、老师与创客，**不需要** PowerShell、Node.js 或编译器：

1. 前往 [**GitHub Releases**](https://github.com/leiwsng/ElectroForge/releases) 下载最新便携包 `ElectroForge-v*-win-x64-portable.zip`（已内置 `libngspice 47`、`MuJoCo 4.1.0`、KiCad 9 符号库与 10 套电路课程案例）。
2. 解压到任意文件夹，双击 **`ElectroForge.exe`** 即可运行。
3. 在启动台任选 **2D 电路示例**（按 **F5** 仿真）或 **3D 积木模板**（含 PID 定距闭环小车，按 **F5** 试跑），按 **F1** 随时打开离线中文手册。

---

## AI 用户 1 分钟接入 MCP（Claude Desktop / Cursor / Gemini CLI / Codex）

解压便携包（首次使用在 `tools/mcp` 目录执行一次 `npm ci`，需 Node.js ≥ 20）后，将以下配置直接粘贴到你的 AI 客户端 MCP 配置文件中（如 `claude_desktop_config.json` / `.cursor/mcp.json` / `~/.gemini/settings.json`）：

```json
{
  "mcpServers": {
    "electroforge": {
      "command": "node",
      "args": [
        "C:/ElectroForge/tools/mcp/server.mjs",
        "C:/ElectroForge/examples"
      ]
    }
  }
}
```

> - 第 2 个参数为允许 AI 读写的工程目录（MCP 自动限制路径沙盒，不会越权访问其他目录）；便携包内会自动发现同级 `ElectroForge.Cli.exe` 与 `libngspice`。
> - 接入后可直接对 AI 说：*“读取 `divider.efproj`，在输出节点并联一个 2 kΩ 电阻，用真实 ngspice 跑直流工作点并告诉我修改前后的 `v(out)`。”*

---

## 实机仿真动态演示（真实 ElectroForge.exe 窗口录制）

> 以下动态画面全部通过 `ElectroForge.exe --record-demos`（由 [`scripts/generate-demo-gifs.ps1`](scripts/generate-demo-gifs.ps1) 调用）从真实运行中的桌面窗口直接录制。

### 1. 2D 过流熔断 → 3D 12° 原生斜坡小车瞬间失速滑落
![2D 过流熔断与 3D 12° 斜坡失速滑落实时联动](docs/assets/demo-slope-fuse-trip.gif)

### 2. AI 仿真闭环：撞墙试跑失败 → 自动加装 3D 测距 + H 桥 → 验证过关
![AI 闭环试跑失败到自动修复过障](docs/assets/demo-ai-closed-loop-fix.gif)

### 3. 进程内 `libngspice` 60 FPS 实时调参示波器 + 3D PID 闭环定距控制
![libngspice 进程内实时调参与 3D PID 定距闭环](docs/assets/demo-pid-libngspice-60fps.gif)

<details>
<summary>展开更多静态界面截图（2D 原理图 / 多表并联 / AC 波特图 / 3D 沙盒）</summary>

| 2D 电路工作台 · 实时虚拟仪器与波形联动 | 3D 机电装配与物理试验场沙盒 |
| :---: | :---: |
| ![2D 电路工作台与示波器实时联动](docs/assets/workbench-2d-scope.png) | ![3D 机电沙盒与障碍场地](docs/assets/workbench-3d-sandbox.png) |

| 多表并联实时测量（电压表/电流表/双示波器） | 交流扫频幅频 + 相频双图导出（RC 低通 −3.01 dBV / −45°） |
| :---: | :---: |
| ![2D 实时表计联动](docs/assets/workbench-2d-meters.png) | ![交流扫频双图导出](docs/assets/ac-bode-export.png) |

</details>

---

## 系统架构与耦合边界（工程透明声明）

```mermaid
flowchart LR
  subgraph UI["桌面双核心工作台 (ElectroForge.exe)"]
    W2D["2D 电路工作台\nKiCad 9 符号 · 60 FPS 实时调参\nDC / 瞬态 / AC 波特图 / 蒙特卡洛 / 逻辑分析仪"]
    W3D["3D 机电沙盒 (Forge3D)\n参数化积木 · 多独立装配体 · 自定义通道\nPWM / PID / 脚本状态机 / 步进电机 / 舵机"]
  end

  subgraph CORE["统一机电核心 (ElectroForge.Core · net8.0 / net481)"]
    ACT["统一执行器契约\nDcBrushedActuatorModel (2D/3D 共用)"]
    COUP["500 Hz 实时机电与控制闭环引擎\n多供电域 KCL/KVL · MOSFET / H 桥 / I²t 熔断\nPWM · PID · 脚本 FSM · 3D 测距/碰撞/限位/光敏"]
    OPT["仿真驱动迭代优化器\nSandboxOptimizer + 事务回滚 AI 副驾"]
  end

  subgraph SOLVERS["真实物理与电路求解器"]
    SPICE["libngspice 47 (ngspice.dll 进程内 · <1 ms)\n自动回退 ngspice_con.exe · 检查点对齐 < 10⁻¹⁵"]
    MJ["MuJoCo 4.1.0 (2 ms 步长)\n原生倾斜斜坡 · 真实竖直重力 · 刚体接触"]
  end

  subgraph EXT["AI 与外部生态"]
    CLI["ElectroForge.Cli.exe"]
    MCP["MCP Server (stdio)\nOpenAI / Gemini / Claude / Codex"]
  end

  W2D <--> SPICE
  W2D <--> ACT
  W3D <--> COUP
  ACT <--> COUP
  COUP <--> SPICE
  COUP <--> MJ
  OPT --> COUP
  CLI --> CORE
  MCP --> CLI
```

### 明确耦合边界与 3D 实时联动支持范围

为了避免“黑盒宣传”，ElectroForge 明确区分两条求解路径及其适用边界：

- **3D 500 Hz（2 ms 步长）实时主循环**：运行 Core 内置的高速机电与控制闭环引擎（多独立供电域 KCL/KVL、电池内阻、电机反电动势、功率管/H 桥/熔断器、3D 传感器、控制层模块），并可通过 `libngspice`（0.33 ms/次）在线性 DC/堵转工况下做逐支路检查点对齐（相对误差 `< 10⁻¹⁵`）。
- **2D 全功能 SPICE 仿真**：直接调用进程内 `libngspice 47`（`ngspice.dll`，内置 KLU 求解器，自动回退 `ngspice_con.exe`），完整支持任意非线性器件与高级分析。

| 器件 / 能力分类 | 3D 500 Hz 实时闭环支持范围 | 2D 完整 `libngspice 47` 支持范围 |
| --- | --- | --- |
| 供电与开关 | `battery_3s` / `battery_2s` / `bench_source`（含内阻）、`switch_toggle`、多独立电路域 | 直流/交流/脉冲/函数发生器、任意串并联电源与地网 |
| 功率与保护 | `power_mosfet`（含 PWM 占空比调制与 $R_{DS(on)}$）、`driver_hbridge`（4 态 + 模拟/PWM 调速）、`driver_tb6612`、`fuse_breaker`（I²t 热熔断） | 完整 SPICE 器件网表与热/光敏开关 |
| 执行器 | `wheel_65` / `wheel_90` / `dc_motor_tt`、`linear_actuator`、`hinge_servo`（支持 `SIG` 闭环）、`stepper_motor`（NEMA-17 `STEP/DIR/EN` 步进定位） | 统一 `DcBrushedActuatorModel`（风扇/输送带/卷扬机） |
| 3D 物理传感器 | `sensor_distance`（实时射线测距）、`sensor_bumper`（碰撞开关）、`sensor_limit`（行程限位）、`sensor_photo`（光敏遮挡）、`sensor_imu` | 环境温度/光照参数化扫描（NTC / Pt100 / 光敏） |
| 控制层闭环模块 | `ctrl_pwm`（PWM 发生器）、`ctrl_pid`（抗饱和 PID）、`ctrl_script`（沙盒表达式/多状态 FSM）、`logic_gate`、`logic_comparator`、`logic_sr_latch`、`logic_delay` | 逻辑反相器、8 路逻辑分析仪 |
| 通用模拟/非线性器件 | 仅支持 `bench_resistor` 分流与静态同步至 2D（**不含** 3D 每步实时运放/BJT/变压器非线性求解） | **完整支持**：理想运放、NPN BJT、变压器、1N4148/1N4007/肖特基/齐纳/LED、AC 波特图、蒙特卡洛、DC/参数/温度扫描 |

---

## 实测性能边界（2 ms 步长 · 纯 CPU · `libngspice` 进程内加速）

实测环境：Windows x64 / 24 逻辑处理器 / **MuJoCo 4.1.0** + **libngspice 47 (`ngspice.dll`)**（详情见 [性能基准报告](docs/PERFORMANCE_BENCHMARKS.zh-CN.md)）：

| 测试场景 | 零件数 | 单步/单次均值 (ms) | P95 (ms) | 吞吐 (步/秒 或 Hz) | 实时倍率 / 加速比 | 备注 |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| 双驱小车耦合步进 | 10 | 0.0090 | 0.0124 | 111,237 步/秒 | 222.5× RT | 60 FPS 预算余量 99.6% |
| 闭环测距 + H 桥 + 熔断 + 挡墙 | 13 | 0.0583 | 0.0742 | 17,160 步/秒 | 34.3× RT | 60 FPS 预算余量 97.2% |
| 双独立装配体（双电路域） | 20 | 0.0165 | 0.0285 | 60,435 步/秒 | 120.9× RT | 60 FPS 预算余量 99.2% |
| 120 块重型四驱结构装配 | 120 | 0.0222 | 0.0283 | 45,000 步/秒 | 90.0× RT | 60 FPS 预算余量 98.9% |
| **libngspice 47 进程内 DLL (DC / 瞬态)** | — | **0.326 / 0.810** | — | **3,068 / 1,234 Hz** | **189× / 64.5×** | 对比子进程 61.6 / 52.3 ms；数值一致 `< 10⁻¹²` |

---

## 现代 .NET 8/10 多目标与双构建通道

`ElectroForge.Core` 已彻底剥离 `System.Web.Extensions` 与 `Microsoft.VisualBasic` 历史依赖，提供双构建方式：

1. **现代 .NET 8/10 SDK 构建（推荐开发与 CI）**：直接打开 [`ElectroForge.sln`](ElectroForge.sln) 或执行 `dotnet build src/Core/ElectroForge.Core.csproj -f net8.0`（支持 `net8.0` / `net8.0-windows` 与 `net481` 多目标，已接入 `.github/workflows/dotnet8-ci.yml`）。
2. **零 SDK Windows 极速构建**：保留 [`build.ps1`](build.ps1)，无须安装 Visual Studio 或 .NET SDK 即可用系统内置 `csc.exe` 一键编译与验收。

---

## 开发者从源码构建（可选）

普通用户请直接使用上方的便携发布包；如需二次开发、修改源码或跑全量回归，展开下方命令：

<details>
<summary>展开源码一键拉取依赖、编译、打包与 E2E 回归命令</summary>

```powershell
# 1. 自动下载并 SHA-256 校验 ngspice 47 (含进程内 ngspice.dll) 与 MuJoCo 4.1.0 运行库
./scripts/setup-deps.ps1

# 2. 编译桌面程序、Core、CLI、SDK 并运行全量 libngspice + MuJoCo + 控制层数值回归
./build.ps1 -NgspiceRoot ./third_party/ngspice/Spice64

# 3. 打包开箱即用的便携发布 ZIP 与 SHA256SUMS.txt
./scripts/package-release.ps1 -Version 0.3.1 -NgspiceRoot ./third_party/ngspice/Spice64

# 4. 可选：运行 MCP、回环模型与 LLM 幻觉回滚 E2E 回归
npm.cmd --prefix mcp ci
npm.cmd --prefix mcp test
node ./scripts/agent/run-llm-e2e.mjs

# 5. 可选：启动真实 ElectroForge.exe 重新录制 3 段实机 GIF
./scripts/generate-demo-gifs.ps1
```

</details>

---

## 更多文档

- [English README](README_EN.md) · [完整操作与快捷键手册](docs/SHORTCUTS_AND_MANUAL.zh-CN.md) · [离线交互指南](docs/guide.html)
- [联合仿真帧率与性能边界实测](docs/PERFORMANCE_BENCHMARKS.zh-CN.md)
- [.NET Framework 4.8.1 → .NET 8/10 迁移评估与进展](docs/DOTNET_MIGRATION_ASSESSMENT.zh-CN.md)
- [架构与工程格式](docs/ARCHITECTURE.md) · [插件与宿主 API](docs/PLUGIN_API.md) · [第三方许可](THIRD_PARTY_NOTICES.md)
- [长期开发路线图](ROADMAP.md) · [GitHub 仓库 About / Topics 配置](docs/GITHUB_REPO_METADATA.md)
