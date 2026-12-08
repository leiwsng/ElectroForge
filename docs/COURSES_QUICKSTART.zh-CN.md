# ElectroForge 大学《电路》课程快速入门与十项验收案例指南

本指南面向中国高校《电路》/《电工电子技术》课程实验与课程设计，说明如何在 ElectroForge Windows 桌面版、CLI 及 MCP 中打开、编辑、仿真并验证十个标准电路实验。

## 一、快速上手（3 分钟完成首个实验）

1. 启动 `ElectroForge.exe`（默认随包内置真实 `ngspice` 求解器）。
2. 打开课程案例：
   - **方法 A（推荐）**：点击工具栏「工具 → 大学电路课程案例 (10 项)…」，选择实验后点击**「加载到画布」**，或直接点击**「运行真实求解误差对照」**查看理论公式与真实 ngspice 数值误差。
   - **方法 B**：点击「打开…」，加载 `examples/courses/` 下任意 `.efproj` 可编辑工程文件。
3. 运行与查看结果：
   - 按 `F5` 运行仿真（直流工作点 / 瞬态波形）。
   - 双击正弦交流电压源可编辑**峰值（Vpk）**、**频率（Hz）**与**初相位（°）**，弹窗同步换算有效值（Vrms = Vpk / √2）。
   - 对于交流稳态、谐振与三相实验，点击「工具 → 交流功率与相量图…」查看各支路 $U_{\text{rms}}$、$I_{\text{rms}}$、有功功率 $P$、无功功率 $Q$、视在功率 $S$、功率因数 $\cos\varphi$、相位差 $\varphi$，并支持一键导出**高清相量图 PNG** 与 **功率表 CSV**。
   - 放置并连接双通道示波器后，可实时读取峰值、峰峰值、有效值、平均值、频率及双通道相位差 $\Delta\varphi(B-A)$，并支持导出高清波形图 PNG 与 CSV。
   - 点击「工具 → 导出高清原理图 PNG（《电路》第六版规范）…」可按 GB/T 4728 /《电路（第六版）》教材印刷风格（纯白无网格、矩形电阻框、半圆弧电感、圆圈源与实心节点）导出原理图；点击「工具 → 生成实验报告 (Markdown)…」可一键输出含仿真参数、BOM、测量数据表、功率分析与理论误差对照的完整实验报告。

## 二、十个课程验收案例对照表

所有工程文件位于 `examples/courses/`，均可通过桌面版编辑或在命令行运行 `ElectroForge.Cli.exe course-verify all` 执行真实 ngspice 数值校验。

| # | 案例文件 | 分析模式 | 核心理论公式与预期 | 主要实测验证点 |
|---|---|---|---|---|
| 1 | `kcl-kvl.efproj` | 直流工作点 (`op`) | $V_a = 7.0\text{ V}$，$I_1 = 5.0\text{ mA}$，$I_2 = -1.5\text{ mA}$，$I_3 = 3.5\text{ mA}$ | 节点电压、支路电流、KCL 残差 $I_1+I_2-I_3=0$ |
| 2 | `thevenin.efproj` | 直流工作点 (`op`) | $U_{oc} = 28/3\text{ V}$，$R_{eq} = 666.67\ \Omega$，$U_{\text{out}} = 5.6\text{ V}$ | 总输出 $5.6\text{ V}$ = $V_1$ 单独 $4.8\text{ V}$ + $V_2$ 单独 $0.8\text{ V}$ |
| 3 | `rc-transient.efproj` | 瞬态 (`tran`, 5 ms) | $\tau = RC = 1\text{ ms}$，$u_C(t) = 5(1-e^{-t/\tau})$ | $u_C(\tau) = 3.1606\text{ V}$，$u_C(5\tau) = 4.9663\text{ V}$ |
| 4 | `rl-transient.efproj` | 瞬态 (`tran`, 5 ms) | $\tau = L/R = 1\text{ ms}$，$i_L(t) = 0.05(1-e^{-t/\tau})$ | $i_L(\tau) = 31.606\text{ mA}$，$u_L(\tau) = 1.8394\text{ V}$ |
| 5 | `rlc-resonance.efproj` | 瞬态 (`tran`, 10 ms) | $f_0 = \frac{1}{2\pi\sqrt{LC}} = 1000\text{ Hz}$，$Z = R = 100\ \Omega$ | $I_{\text{rms}} = 70.71\text{ mA}$，$P = 0.50\text{ W}$，$\text{PF} = 1.0$，$Q_L+Q_C=0$ |
| 6 | `ac-steady.efproj` | 瞬态 (`tran`, 120 ms) | 50 Hz RL 电路，$X_L = R = 100\ \Omega$，$|Z| = 141.42\ \Omega$ | $I_{\text{rms}} = 50.0\text{ mA}$，$P = 0.25\text{ W}$，$Q_L = +0.25\text{ var}$，$\text{PF} = 0.7071$ |
| 7 | `three-phase-y.efproj` | 瞬态 (`tran`, 60 ms) | 50 Hz 对称三相 Y 接，$U_{p,\text{rms}} = 8.4853\text{ V}$，$R = 100\ \Omega$ | $I_p = 84.85\text{ mA}$，三相总有功功率 $P = 2.16\text{ W}$ |
| 8 | `three-phase-delta.efproj` | 瞬态 (`tran`, 60 ms) | 50 Hz 对称三相 Δ 接，$U_{L,\text{rms}} = 14.6969\text{ V}$，$R = 100\ \Omega$ | 单相 $2.16\text{ W}$，总有功功率 $P = 6.48\text{ W}$（星形 3 倍） |
| 9 | `three-phase-unbalanced.efproj` | 瞬态 (`tran`, 60 ms) | 无中线不对称负载 $100/200/400\ \Omega$ | 中性点位移电压 $U_{N'N,\text{rms}} = U_p/\sqrt{7} = 3.2071\text{ V}$ |
| 10 | `power-factor.efproj` | 瞬态 (`tran`, 120 ms) | RL 支路并联补偿电容 $C = 15.9155\ \mu\text{F}$ | 视在功率由 $0.3536\text{ VA}$ 降至 $0.2500\text{ VA}$，$\text{PF} \to 1.000$ |

## 三、命令行与 MCP 自动化复现

```powershell
# 列出 10 项课程案例
.\tools\ElectroForge.Cli.exe course-list

# 一键使用真实 ngspice 校验全部 10 项课程案例（返回理论值、实测值与误差百分比）
.\tools\ElectroForge.Cli.exe course-verify all

# 计算任意交流工程的稳态功率、功率因数与有效值相量
.\tools\ElectroForge.Cli.exe ac-power examples\courses\power-factor.efproj
```

MCP 客户端（如 Claude / Codex / Antigravity）同样可直接调用 `list_course_cases`、`verify_course_case` 与 `ac_power_report` 完成自动出题、求解校验与实验报告数据汇总。
