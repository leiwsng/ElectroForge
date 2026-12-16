# ElectroForge 完整操作与快捷键手册

本文档收纳从 README 迁出的详细操作说明与快捷键参考。离线图形化引导页见 [docs/guide.html](guide.html)（桌面内按 **F1** 随时打开）。

## 一、全局与工作台快捷键

| 快捷键 | 功能 |
| --- | --- |
| `F1` | 打开离线中文使用指南 (`docs/guide.html`) |
| `F5` | 运行当前阶段主仿真（2D 原理图求解 / 3D 机电物理试跑） |
| `Shift+F5` | 2D 原理图直接运行瞬态分析并刷新示波器波形 |
| `Ctrl+Shift+H` | 打开启动台（切换 2D 电路工程 / 3D 机电沙盒 / 示例） |
| `Ctrl+1` / `Ctrl+2` | 在 **2D 电路工作台** 与 **3D 机电沙盒** 之间快速切换 |
| `Ctrl+K` | 打开命令箱 / AI 工程助手 |
| `Ctrl+J` | 展开或折叠右侧 AI 工程助手面板 |
| `Ctrl+N` / `Ctrl+O` / `Ctrl+S` | 新建 / 打开 / 保存工程（覆盖保存自动轮转 `.efproj.bak`） |
| `Ctrl+Z` / `Ctrl+Y` / `Ctrl+Shift+Z` | 撤销 / 重做 |
| `Ctrl+F` | 聚焦左侧元件搜索框（支持中文名称、型号、库名） |
| `Ctrl+W` | 在 2D 画布打开元件选择器 |

## 二、2D 电路工作台与虚拟仪器详细操作

### 原理图绘制与接线
- 从左侧元件库直接拖入画布，或双击条目后在画布点击放置，按 `Esc` 取消。新放置的元件两端均未接线，包括电压源、电流源和电池。
- 单独放置 **GND 接地**，再从一个端子拖到另一个端子，或依次点击两个端子完成连线。右键导线可删除，右键端子可断开，右键符号可翻转/旋转/删除，双击元件可编辑参数。
- 画布支持中键/右键/空格平移、围绕指针滚轮缩放；拖动空白区域框选，按 `Shift` 点击增减选区，拖动选中项批量移动；`Ctrl+D` 复制独立元件或模块，`Delete` 删除。
- 右键导线可添加路径点并拖动，或恢复自动布线；选中两个模块后可从 **工具 → 连接所选模块总线** 按顺序逐位接线。
- 右键端点或导线可高亮整个网络，按 `Esc` 清除；双击 **工具 → 电气规则检查** 中的告警行可直接跳回并高亮该网络。

### 仿真、探针与虚拟仪器
- 按 `F5` 在独立结果窗口查看数值与波形（不挤压原理图画布面积）；开启工具栏 **实时** 与 **就地读数** 后，停止编辑约 350 ms 自动重算电路与虚拟仪器。
- **探针快捷操作**：`Ctrl+点击` 测节点电压或支路电流；`Ctrl+Shift` 依次点击正端与参考端测两点压差；也可右键端子/元件直接绑定到万用表或示波器通道。
- **交流扫频与参数扫描**：在 **仿真设置 → 交流扫频** 选择激励源和频率范围查看幅值/相位波特图（支持双图 PNG 与 CSV + `.notes.txt` 导出）；在 **工具** 中可使用元件参数扫描、温度扫描、蒙特卡洛容差分析、逻辑分析仪和直流/交流功率报告。
- **开源符号库与导出**：内置 KiCad 9.0.0 官方 Device、Diode、Simulation_SPICE、Switch 库；支持第三方 `.kicad_sym` 手动映射模型、`.efdevice` 封装、SPICE / Multisim (`.cir`) / KiCad 9 (`.kicad_sch`) 导出以及国标高清原理图 PNG 与 Markdown 实验报告导出。

### 2D 机电运行窗口（保留与 3D 统一契约）
- 按 `Ctrl+K → 组装设备` 可离线构建温控风扇、减速输送带、卷扬升降机并在 **机电运行** 播放窗口调节温度与负载。
- 2D 直流电机/输送带/卷扬机与 3D MuJoCo 执行器共用同一 `DcBrushedActuatorModel` 机电契约（默认风扇 40 °C 达 **2,728 rpm / 1.143 A / 0.0286 N·m**；2 kg 输送带 2 s 送料 **1.370 m**；1.5 kg 卷扬机 2 s 提升 **0.568 m**）。

## 三、3D 机电沙盒详细操作

### 搭建、接线与多装配体控制
- 从底部零件栏选积木在 20 mm 网格上贴面放置；打开 **自由网格** 可在空地另搭独立装配体。
- `R` 水平旋转，`F` 翻转朝向，`M` 镜像，`Esc` 放下；`Ctrl+单击` 多选，`Ctrl+A` 全选，`G` 移动，`Ctrl+D` 复制选区与内部接线。
- 按 `W` 手动接线或点击 **智能接线**（多独立装配体各自有电池时自动隔离为独立电路网络）。
- 支持功率器件与 3D 反馈闭环：`power_mosfet`（N-MOSFET 开关管）、`driver_hbridge`（全桥 H 桥）、`fuse_breaker`（I²t 过流熔断保护器）、`sensor_bumper`（碰撞微动开关）、`sensor_limit`（行程限位开关）、`sensor_distance`（3D 测距传感器）、`sensor_photo`（光敏传感器）。
- **控制器与自定义通道**：默认 `W/S` 调油门、`A/D` 调转向、`X` 归零、`Space` 主电源、`P` 暂停、`R` 重置位姿、`H` 聚焦；并支持为任意执行器/MOSFET 绑定自定义命名控制通道（`channel:<name>`）与分域电源通道（`power:<name>`）。

### 自由造场与碰撞包络轨迹预测
- 点击 **自由造场 → 预测轨迹 · 2 秒**，采用真实 MuJoCo 4.1.0 物理引擎与车体 2D 碰撞包络扫描，在障碍碰撞点自动截断安全轨迹并给出红叉预警与最小净距。
- 场地坡度采用 **MuJoCo 原生倾斜静态几何体**（保持真实竖直重力 `0 0 -9.81`），斜坡、挡墙、台阶与自由落体机构可自然共存。
- 支持最多 256 个静态障碍物；选中障碍按 `R` 旋转 15°，`Ctrl+D` 复制，右键拖动平移，滚轮缩放。

## 四、CLI 与 MCP 常用命令

```powershell
# 2D 电路与仿真
./tools/ElectroForge.Cli.exe simulate ./examples/fan.efproj op
./tools/ElectroForge.Cli.exe diagnose ./examples/fault.efproj ./examples/monitor.csv
./tools/ElectroForge.Cli.exe sweep-parameter ./examples/fault.efproj op R2 1000 2000 250
./tools/ElectroForge.Cli.exe export-kicad ./examples/rectifier-scope.efproj ./rectifier.kicad_sch

# 3D 机电沙盒、碰撞包络预测、仿真迭代过障与性能基准
./tools/ElectroForge.Cli.exe blocks-demo ./car.efproj
./tools/ElectroForge.Cli.exe blocks-predict-trajectory ./car.efproj 2.0 1.0 0.0
./tools/ElectroForge.Cli.exe blocks-optimize-arena ./car.efproj ./car-opt.efproj "面对前方挡墙自动避障" 6
./tools/ElectroForge.Cli.exe blocks-bind-channel ./car.efproj ./car-ch.efproj <blockId> carA_drive
./tools/ElectroForge.Cli.exe benchmark-cosim 500
```
