---
name: ef-circuit-validation
description: "验证 ElectroForge 电路数值、拓扑、SPICE 导出、探针与波形；仅在仿真或电气行为变化时加载。"
---

# ef-circuit-validation

1. 阅读 src/Core/SpiceSolver.cs、SpiceFormat.cs、SchematicConnections.cs 中与任务有关的方法，以及 tests/Verify.cs 对应断言；不要扫描全部源码。
2. 用节点、元件、SI 单位、参考地、源极性、分析类型写出独立预期。DC、AC、瞬态分别处理；明确 AC 是峰值、有效值还是复数相量，以及相角约定。
3. 先计算解析基准：等值 1 kΩ 电阻的 5 V 分压输出 2.5 V；RC 阶跃在 τ=RC 时达到终值的 1−exp(−1)。三相检查相序、相/线量及 √3 关系，不套用到不对称负载。
4. 使用 scripts/agent/verify.ps1 -Layer Build -NgspiceRoot <Spice64> 从当前源码构建并执行既有数值验证。需要复现单个电路时，用新构建 tools/ElectroForge.Cli.exe sample divider <work中的新文件>，再 simulate <文件> op。检查每个原生命令退出码。
5. 比较解析值、真实 ngspice 输出与 UI 探针；规定 |actual−expected| <= atol + rtol*|expected|，在零附近使用绝对容差。拒绝 NaN、Infinity、空波形、错单位和无收敛输出。不得放宽容差掩盖问题。
6. 检查浮地、断路、短路、电流符号、功率平衡、时间/频率采样长度、无效参数及导入导出后的拓扑。新放置电源不得自动把端子接地。
7. 按需加载 ef-regression 执行受影响回归。报告网表/输入、求解器路径、命令、实际值、误差、容差与模型限制；仿真不等于实物安全认证。
