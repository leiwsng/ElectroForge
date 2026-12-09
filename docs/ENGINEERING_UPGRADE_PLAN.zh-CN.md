# ElectroForge 3D 装配与机电联合仿真工程化升级方案

> **定位**：AI 原生、开源、插件化的专业机电设备设计与仿真平台（Besiege 级高效装配交互 + FreeCAD/SolidWorks/Webots/Simscape 级工程物理能力）。  
> **架构原则**：严格复用现有 C#/.NET Core、ngspice 47、MuJoCo 4.1.0 P/Invoke、HelixToolkit.Wpf、CLI 与 MCP 架构，Core 无界面、UI 薄壳调用，所有新增数据结构向后兼容既有 `.efproj`。

---

## 一、现有代码审计结论

已对 `src/Core`、`src/Desktop`、`src/Cli`、`mcp/` 与 `tests/Verify.cs` 完成全面审查并运行基线回归（`scripts/agent/verify.ps1 -Layer All`，Build + MCP + Mock + 真实 ngspice 47 + 真实 MuJoCo 4.1.0 全部通过）：

| 模块 | 已有能力（直接复用） | 当前工程短板（本轮升级重点） |
| --- | --- | --- |
| 零件系统 (`BlockAssembly.cs`, `BlockVisuals.cs`) | 17 种 SI 积木、24 向离散朝向、20 mm 网格、并查集刚体合并、复合几何外观描述符 | 缺少独立**轴、轴承、齿轮、独立车轮、独立电机、弹簧、滑轨**；缺少**实例级参数覆盖**（电压/质量/齿比/阻尼/外载荷）、**材料库**、**解析转动惯量**与**标准机械连接接口** |
| 机械约束与装配 (`BlockAssembly.cs`) | 贴面吸附、隐式轮/铰链/推杆关节编译到 MJCF | 缺少显式 `BlockConstraint`（固定/旋转/移动/齿轮/弹簧/万向），缺少连接面/孔位/同轴轴线自动识别与约束推断 |
| 物理与机电耦合 (`MuJoCoRuntime.cs`, `BlockCircuitSync.cs`) | MuJoCo 4.1.0 60fps 实时步进、母线内阻+反电动势耦合、3D→2D 同步与 ngspice 校核、CSV 导出与确定性回放 | 电池电压/电机参数硬编码在型号判断中，改参数无法实时影响仿真；`SimFrame` 缺少**转矩 (N·m)** 与**电/机械功率 (W)**；独立电机+轴+轴承+轮拓扑尚未贯通耦合 |
| 插件扩展 (`Plugins.cs`) | `IElectroForgePlugin` 支持电路求解器、器件、格式、视图与 Agent 工具 | 尚未暴露**物理求解器 (`IPhysicsEngine`)** 与**机械零件/CAD 提供者 (`IMechanicalPartProvider`)** 扩展接口 |
| Agent / CLI / MCP (`BlockAgent.cs`, `Program.cs`, `mcp/server.mjs`) | 积木放置、接线、自动优化、MuJoCo 运行 | 缺少设置实例参数、显式创建/查询/删除机械约束、读取速度/电流/转矩/功率完整曲线的结构化 API |
| 桌面 3D 交互 (`Forge3DView.cs`) | 稳定转盘相机、幽灵预览、3D 接线、撤销重做、运行/回放、Vbus/I/v/Pitch 曲线 | 缺少**零件树**、**属性面板**（实时编辑参数）、**3D 约束可视化**、运行态**暂停/继续/重置**按钮、**转矩/功率曲线** |

---

## 二、分阶段实施方案

### 阶段一（本轮优先交付）：最小可验证机电联合仿真闭环（电动小车）
1. **M1.1 参数化零件与材料/接口模型** (`src/Core/MechanicalEngineering.cs`, `BlockAssembly.cs`, `BlockVisuals.cs`)
   - 新增标准材料库 `MaterialCatalog`（6061-T6 铝、45# 钢、丁腈橡胶、ABS、黄铜等，含密度与摩擦系数）。
   - `BlockInstance` 扩展向后兼容字段：`Label`、`MaterialId`、`Params`（支持覆盖 `massKg`、`voltageV`、`internalResistanceOhm`、`armatureResistanceOhm`、`ke`、`kt`、`gearRatio`、`efficiency`、`radiusM`、`lengthM`、`stiffness`、`damping`、`loadTorqueNm`、`externalForceN`）。
   - 补齐 7 类核心工程机械零件：`dc_motor_tt`（独立直流减速电机）、`shaft_steel`（钢制传动轴）、`bearing_608`（608 滚珠轴承）、`wheel_hub_65`（65mm 独立车轮）、`gear_spur`（模数直齿轮）、`spring_damper`（螺旋弹簧阻尼器）、`linear_rail`（直线滑轨滑块）。
   - 为所有零件定义 `MechanicalPort`（`FaceMount`、`ShaftMale`、`BoreFemale`、`GearMesh`、`RailCarriage`、`SpringEnd`）及真实转动惯量张量计算 `ComputeInertiaTensor()`。
2. **M1.2 显式机械约束与自动装配识别** (`src/Core/BlockAssembly.cs`, `MechanicalEngineering.cs`)
   - 在 `BlockAssembly` 中新增 `Constraints` (`List<BlockConstraint>`)，支持 `fixed`（固定副）、`revolute`（旋转副）、`prismatic`（移动副）、`gear`（齿轮副）、`spring_damper`（弹簧阻尼）、`universal`（万向副），含轴线、锚点、限位、阻尼、刚度与传动比。
   - 实现 `DetectCandidateMates()` 自动识别贴合面、同轴轴孔（电机↔轴↔轴承↔车轮）与齿轮啮合，并可一键自动推断/生成约束；MJCF 编译器将显式约束真实编译为 MuJoCo `<joint>`、`<weld>`、`<equality><joint>` 与 `<inertial>`。
3. **M1.3 双向机电耦合与插件化求解架构** (`src/Core/MuJoCoRuntime.cs`, `BlockCircuitSync.cs`, `Plugins.cs`)
   - 引入 `IElectromechanicalCoupler` 与 `IPhysicsEngine` 插件接口（默认 `MuJoCoPhysicsEngine` + `LumpedBusCoupler`）。
   - `StepCoupled` 与 `BlockCircuitSync` 统一读取实例参数（电压、内阻、电枢电阻、Ke/Kt、减速比、质量、外部负载转矩），支持独立电机通过旋转副驱动车轮以及集成电机轮。
   - `SimFrame` 与 `SimTelemetryCsv` 扩展记录 `TotalTorqueNm`、`ElectricalPowerWatts`、`MechanicalPowerWatts`，实时反映 `P_elec = V_bus * I` 与 `P_mech = sum(tau * omega)`。
   - 提供模块化解耦电动小车参考装配 `BlockAssembly.DemoModularCar()`（底盘 + 电池 + 开关 + 独立电机 + 轴 + 轴承 + 独立车轮 + 旋转副）。
4. **M1.4 Agent / CLI / MCP 结构化 API** (`src/Cli/Program.cs`, `mcp/server.mjs`)
   - 新增 CLI 与 MCP 工具：`set_block_params`、`add_constraint`、`remove_constraint`、`list_constraints`、`inspect_assembly`、`run_coupled_sim`（返回速度、电流、转矩、功率时序与汇总指标）。
5. **M1.5 桌面 3D 工程交互升级** (`src/Desktop/Forge3DView.cs`)
   - 侧边栏新增**零件与约束树**、**属性检查器**（选中零件即可修改电压/质量/材料/齿比/负载并支持撤销重做）。
   - 3D 视口新增**约束可视化**（旋转轴箭头、移动副导轨、固定副标记，可开关）。
   - 运行控制栏新增**暂停 / 继续 / 重置**按钮；遥测曲线扩展显示**速度、电流、转矩、电功率**。
6. **M1.6 第一阶段自动化验收测试** (`tests/Verify.cs`, `mcp/verify.mjs`)
   - 组装电动小车（底盘、车轮、车轴、轴承、电机、电池）并自动/显式建立旋转约束与电路连接；
   - 真实 MuJoCo 4.1.0 + 耦合电路运行，验证：有重力/摩擦/碰撞、电机真实驱动车轮前进；
   - 参数敏感性物理验收：降低电压 → 速度与电流下降；增加底盘质量 → 加速度下降、起步电流上升；增加机械负载转矩 → 电流与转矩上升、稳态转速下降；
   - 验证速度、电流、转矩、功率曲线完整非空且满足能量关系 `P_elec >= P_mech > 0`；
   - 验证 `.efproj` 保存、重新加载后参数/约束/仿真结果逐帧确定性复现（`maxDelta == 0`）。

### 阶段二（后续扩展）：高阶机电机构与 `ngspice.dll` 锁步
- 接入 `ngspice.dll` 共享库锁步耦合器（支持 H 桥、PWM、MOSFET、运放等非线性电路实时驱动 MuJoCo）。
- 完善多级齿轮箱、四连杆、曲柄滑块与 6-DOF 机械臂约束求解。
- 接入 STEP/IGES/GLTF 外部 CAD 零件导入插件与凸分解碰撞体生成。

### 阶段三（后续扩展）：AI 自主闭环设计与协作生态
- AI 基于真实仿真曲线与诊断自动迭代机械拓扑、参数与控制律。
- 插件市场与开源标准件库（GB/ISO 轴承、齿轮、铝型材、电机数据手册）。
