# ElectroForge

**ElectroForge** 是开源、离线优先、AI 原生的 Windows **2D 电路仿真工作台与 3D 机电联合仿真沙盒**。

2D 原理图工作台（真实 **ngspice 47**）与 3D 机电装配沙盒（真实 **MuJoCo 4.1.0**）作为**并列双核心**共用同一工程模型与机电耦合契约：只做电路时无需配置 3D 运行库即可完成绘制、求解、虚拟仪器测量与交付；做机电系统时可直接在 3D 拼装、接线、造场试跑，并与 2D 电路实时双向联动。

[离线中文使用指南 (docs/guide.html)](docs/guide.html) · [完整操作与快捷键手册](docs/SHORTCUTS_AND_MANUAL.zh-CN.md) · [联合仿真性能实测报告](docs/PERFORMANCE_BENCHMARKS.zh-CN.md) · [长期路线图](ROADMAP.md)

---

## 实机界面一览

| 2D 电路工作台 · 实时虚拟仪器与波形联动 | 3D 机电装配与物理试验场沙盒 |
| :---: | :---: |
| ![2D 电路工作台与示波器实时联动](docs/assets/workbench-2d-scope.png) | ![3D 机电沙盒与障碍场地](docs/assets/workbench-3d-sandbox.png) |

| 多表并联实时测量（电压表/电流表/双示波器） | 交流扫频幅频 + 相频双图导出（RC 低通 −3.01 dBV / −45°） |
| :---: | :---: |
| ![2D 实时表计联动](docs/assets/workbench-2d-meters.png) | ![交流扫频双图导出](docs/assets/ac-bode-export.png) |

---

## 系统架构

```mermaid
flowchart LR
  subgraph UI["Windows 桌面双核心工作台 (ElectroForge.exe)"]
    W2D["2D 电路工作台\n原理图 · KiCad 9 符号 · 虚拟仪器\nDC / 瞬态 / AC 扫频 / 蒙特卡洛 / 逻辑分析仪"]
    W3D["3D 机电沙盒 (Forge3D)\n参数化积木 · 多独立装配体 · 自定义通道\n自由造场 · 碰撞包络 2s 轨迹预测"]
  end

  subgraph CORE["统一机电核心 (ElectroForge.Core.dll)"]
    ACT["统一执行器契约\nDcBrushedActuatorModel (2D/3D 共用)"]
    COUP["双向机电与闭环反馈引擎\n多电路域 KCL/KVL · MOSFET / H 桥 / I²t 熔断\n3D 碰撞 · 限位 · 测距 · 光敏传感器"]
    OPT["仿真驱动迭代优化器\nSandboxOptimizer + 事务回滚 AI 副驾"]
  end

  subgraph SOLVERS["真实物理与电路求解器"]
    SPICE["ngspice 47\n电路直流/瞬态/交流求解与堵转对齐"]
    MJ["MuJoCo 4.1.0 (2 ms 步长)\n原生倾斜斜坡 · 真实竖直重力 · 刚体接触"]
  end

  subgraph EXT["AI 与外部生态"]
    CLI["ElectroForge.Cli.exe"]
    MCP["MCP Server (stdio)\nOpenAI / Gemini / Claude / Codex"]
  end

  W2D <--> ACT
  W3D <--> COUP
  ACT <--> COUP
  COUP <--> SPICE
  COUP <--> MJ
  OPT --> COUP
  CLI --> CORE
  MCP --> CLI
```

---

## 核心能力（2D 与 3D 双主线）

### 1. 2D 电路仿真与虚拟仪器工作台
- **原理图与符号库**：内置官方 KiCad 9.0.0 符号库（Device、Diode、Simulation_SPICE、Switch），支持自定义 `.kicad_sym` 映射、子电路模块封装（`.efdevice`）与电气规则检查（ERC）。
- **多模式真实 ngspice 47 求解**：直流工作点、瞬态分析、直流扫描、交流扫频（幅频+相频波特图）、元件参数扫描、温度扫描、蒙特卡洛容差分析、8 路逻辑分析仪、直流/交流功率与相量图、10 项《电路》课程案例。
- **独立结果窗与虚拟仪器实时联动**：示波器、万用表、电压表、电流表、功率计、函数发生器、波特图仪按需重算；支持 CSV + 同名 `.notes.txt` 可追溯测量说明、国标高清 PNG、Markdown 实验报告，以及 SPICE / Multisim (`.cir`) / KiCad 9 (`.kicad_sch`) 导出。
- **2D 机电运行窗口**：保留温控风扇、减速输送带、卷扬升降机交互窗口，并与 3D 执行器共享同一 `DcBrushedActuatorModel` 电气-机械模型契约。

### 2. 3D 机电装配与真物理闭环沙盒
- **原生 MuJoCo 倾斜静态斜坡**：彻底取消全局倾斜重力近似，始终采用真实竖直重力 `0 0 -9.81`，斜坡、台阶、挡墙与自由落体机构自然共存不穿帮。
- **多独立装配体与自定义控制通道**：打破“双控制轴 + 单母线”限制，支持多台独立装配体各自拥有独立电路域、分域电源开关与自定义命名控制通道（`channel:<name>`）。
- **功率驱动与 3D 物理反馈闭环**：补齐 N-MOSFET 功率管（`power_mosfet`）、全桥 H 桥（`driver_hbridge`）、电源内阻、I²t 过流熔断器（`fuse_breaker`）及 3D 碰撞/限位/测距/光敏传感器，实现 **3D 物理工况 → 2D 电路响应 → 反向改变 3D 运动** 的硬实时闭环。
- **带碰撞包络截断的 2 秒轨迹预测**：追踪车体真实 2D 旋转碰撞包络，自动在首撞障碍点截断安全路径并给出红叉与最小净距预警。
- **仿真驱动迭代过障**：内置 `SandboxOptimizer` 与带事务回滚保护的 AI 副驾，可结合真实 MuJoCo + ngspice 试跑结果自动加装测距+H 桥避障或升级驱动直到过关。

---

## 实测性能边界（2 ms 步长 · 纯 CPU）

实测环境：Windows x64 / .NET Framework 4.8.1 / MuJoCo 4.1.0 + ngspice 47（详情见 [性能基准报告](docs/PERFORMANCE_BENCHMARKS.zh-CN.md)）：

| 测试场景 | 零件数 | 单步均值 (ms) | P95 (ms) | 吞吐 (步/秒) | 实时倍率 | 60 FPS 预算余量 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 双驱小车耦合步进 | 10 | 0.0093 | 0.0130 | 107,835 | 215.7× | 99.6% |
| 闭环测距 + H 桥 + 熔断 + 挡墙 | 13 | 0.0611 | 0.1005 | 16,363 | 32.7× | 97.1% |
| 双独立装配体（双电路域） | 20 | 0.0146 | 0.0207 | 68,333 | 136.7× | 99.3% |
| 120 块重型四驱结构装配 | 120 | 0.0212 | 0.0274 | 47,241 | 94.5× | 99.0% |
| ngspice 47 外部子进程 DC/瞬态 | — | 64.3 / 74.4 | — | 15.6 / 13.4 Hz | — | 检查点对齐 `< 10⁻¹⁵` |

---

## 快速开始（一键拉取依赖 / 构建 / 打包发布）

### 方式一：直接使用便携发布包
在 GitHub Releases 下载 `ElectroForge-v*-win-x64-portable.zip`，解压后双击 `ElectroForge.exe`（按 **F1** 打开离线指南，**F5** 运行仿真）。

### 方式二：从源码一键准备依赖并构建
```powershell
# 1. 自动下载并 SHA-256 校验 ngspice 47 与 MuJoCo 4.1.0 Windows x64 运行库
./scripts/setup-deps.ps1

# 2. 编译桌面程序、Core、CLI、SDK 并运行全量 ngspice + MuJoCo 数值回归
./build.ps1 -NgspiceRoot ./third_party/ngspice/Spice64

# 3. 打包开箱即用的便携发布 ZIP 与 SHA256SUMS.txt
./scripts/package-release.ps1 -Version 0.2.0 -NgspiceRoot ./third_party/ngspice/Spice64

# 4. 可选：运行 MCP、回环模型与 LLM 幻觉回滚 E2E 回归
npm.cmd --prefix mcp ci
npm.cmd --prefix mcp test
node ./scripts/agent/run-llm-e2e.mjs
```

---

## 更多文档

- [完整操作与快捷键手册](docs/SHORTCUTS_AND_MANUAL.zh-CN.md) · [离线交互指南](docs/guide.html)
- [联合仿真帧率与性能边界实测](docs/PERFORMANCE_BENCHMARKS.zh-CN.md)
- [.NET Framework 4.8.1 → .NET 8/10 迁移止损点评估](docs/DOTNET_MIGRATION_ASSESSMENT.zh-CN.md)
- [架构与工程格式](docs/ARCHITECTURE.md) · [插件与宿主 API](docs/PLUGIN_API.md) · [第三方许可](THIRD_PARTY_NOTICES.md)
- [长期开发路线图](ROADMAP.md) · [GitHub 仓库 About / Topics 配置](docs/GITHUB_REPO_METADATA.md)
