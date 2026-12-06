# 上游调查与独立版选型

2026-12-05。调查结果来自前一轮保存的源码快照、Git 历史、锁文件和构建记录。ElectroForge 最终选择独立 WinForms 工作台，使用自身工程格式、品牌、图形和交互。Multisim 截图用于了解命令区、元件树、原理图及结果面板的位置关系，成品中的文字工具栏、配色和原理图绘制均为 ElectroForge 自有实现。

| 候选 | 固定源码与证据 | 结论 |
| --- | --- | --- |
| Circuit Lab | MIT，`34b448777bdfac2d2d4b4fd1367f50beb151848a`。`src/editor/Workspace.tsx`、`src/circuit/solver.ts` 和 `src/three` 分别为编辑、近似求解和三维。前一轮 `npm ci`、构建通过，Vitest 12 个文件共 463 项通过。 [固定源码](https://github.com/circuitlab-app/circuitlab/tree/34b448777bdfac2d2d4b4fd1367f50beb151848a) | 原理图和交互调研证据，电路求解采用 ngspice。 |
| Spacebench | MIT，0.1.0，`4a0006a50c71c8be6ed004728045a122fb9289fd`。`src/editor/netlist.ts`、`src/kirk/compile.ts`、`src/lib/ai/agent.ts`、Rust ngspice 桥。前一轮原始前端构建通过。历史试验分支在 Windows 接入 ngspice 后 204 项通过、191 项跳过，浏览器复现 RLC 波形。 [固定源码](https://github.com/techkush/spacebench/tree/4a0006a50c71c8be6ed004728045a122fb9289fd) | 历史 Fork 留作选型证据。独立交付的运行时和工程无 Spacebench 依赖。 |
| designElectronics | MIT，`5c7f7b9f68b3ffe660360e8d3f496d89090d0047`。`doc.cpp` 实现 `.dez`，`mcp.cpp` 提供工具，`sim.cpp` 自带近似瞬态求解。核对源码、stdio 和自测入口。 [固定源码](https://github.com/rORrEtboLt/designElectronics/tree/5c7f7b9f68b3ffe660360e8d3f496d89090d0047) | MCP 边界可参考，未构建 SDL3 应用。 |
| tscircuit | MIT，0.0.3313，`eb6bea477c725e1add6aaf1b31bca55869d41a99`。入口、smoke fixture 和锁文件表明可产出 Circuit JSON，并连接 SVG、PCB、GLTF、SPICE 与制造数据包。 [固定源码](https://github.com/tscircuit/tscircuit/tree/eb6bea477c725e1add6aaf1b31bca55869d41a99) | 后续可评估格式转换，未构建 Bun 工程。 |

## 专业组件

- ngspice 47 已采纳。桌面、C# Core、CLI、MCP 共享真实求解。当前回归用直流分压和 RC/RL 解析解对照，同时校验灯、风扇与故障示例。 [官方发布与源代码](https://sourceforge.net/projects/ngspice/files/ng-spice-rework/47/)
- Helix Toolkit WPF 2.27.3 已采纳，用于原生三维视口以及 OBJ/STL 网格导入。Three.js 0.180.0（r180 `0af9729d0c143a86a1d725d6e2c3ad83301f3f34`）在历史分支用于 PCB 预览，后续在评估 GLB/glTF 与浏览器嵌入时可再比较。 [Helix Toolkit](https://github.com/helix-toolkit/helix-toolkit/tree/v2.27.3) [Three.js r180](https://github.com/mrdoob/three.js/tree/r180)
- AVR8js 0.21.0（`898f76c787762c8ee3ef7ca93c7b429b67a518d7`）和 Wokwi Elements 1.9.2（`3c8178e6eccd94f89a197182954a4bf9d3e6a76b`）在历史分支分别对应 AVR 模拟与 Web 元器件外观。独立版目前只引用固件资料，后续先验证选定芯片、外设与时序。 [AVR8js](https://github.com/wokwi/avr8js/tree/v0.21.0) [Wokwi Elements](https://github.com/wokwi/wokwi-elements/tree/v1.9.2)
- KiCad 公开格式和命令行值得作为 PCB 互操作验证基准。历史分支检查过 `.kicad_sch` 导入导出和转换后的符号库，独立 v0.1 随包提供自己的符号。采用 KiCad 软件、格式或资产时分别核对授权。 [KiCad 许可](https://www.kicad.org/about/licenses/)
- OpenModelica 是多物理场与 FMI 联合仿真候选。下一阶段需要跑小型 FMU，验证单位、步长、误差、停止与运行时的授权条件。 [OpenModelica 源码](https://github.com/OpenModelica/OpenModelica) [OpenModelica 许可](https://openmodelica.org/home/download/)
- MCP 采用官方 TypeScript SDK 1.32.2 和 Zod 4.3.6，复用 stdio 协议和结构化参数校验。独立 v0.1 用本机 MCP 客户端测试真实求解、工程修改、导出和目录边界。 [MCP TypeScript SDK](https://www.npmjs.com/package/@modelcontextprotocol/sdk/v/1.32.2) [Zod](https://www.npmjs.com/package/zod/v/4.3.6)

实际随包组件及版本的许可和限制见 [第三方通知](../THIRD_PARTY_NOTICES.md)。

## 工作台与仪表的参考

- KiCad 文档展示网格对齐、正交接线、未接端子的形状、网络交点和电气规则检查。ElectroForge 用自己的符号绘制实现网格吸附、参考地、左右翻转与端子状态，并以网络名为电气事实。视觉约定参考常见工程惯例，尚未作正式 IEC 60617 逐项符合性验证。 [KiCad 原理图编辑器](https://docs.kicad.org/9.0/en/eeschema/eeschema.html) [IEC 60617 数据库](https://webstore.iec.ch/en/publication/2723)
- LTspice 的图上探针、追踪叠加和游标用于缩短从原理图到数值的路径。ElectroForge 使用 Ctrl+端子探测、同单位双曲线和鼠标采样游标。 [Analog Devices 波形指南](https://analogdevicesinc.github.io/ltspice-reference/ai_ref/WAVEFORM-VIEWER-GUIDE.html)
- Qucs-S 对分析配置和结果数据有明确入口。ElectroForge 在共享求解路径上增加了 ngspice 直流电压源扫描，结果独立提供扫描坐标。 [Qucs-S 结果展示](https://qucs-s-help.readthedocs.io/en/latest/overview/displaying-results.html) [ngspice 手册](https://ngspice.sourceforge.io/docs/ngspice-manual.pdf)
