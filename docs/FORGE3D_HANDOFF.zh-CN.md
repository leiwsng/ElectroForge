# Forge3D 交接说明（2026-12-08）

## 1. 目标

把 ElectroForge 做成**像 Steam《围城》（Besiege）一样用积木搭三维电子机械**的专业工具，并与 AI 深度融合。
**不是游戏**：没有关卡和分数；使用 SI 单位、真实型号零件、真实物理与电路求解，输出 BOM 和工程报告。

完整方案（已获用户批准）：`C:\Users\何磊\.gemini\antigravity\brain\563f61fb-6ef0-4682-a244-6b4b6e8ba966\forge3d_plan.md`

## 2. 已定决策

| 项 | 决定 |
| --- | --- |
| 三维物理 | **MuJoCo**（`mujoco.dll`，P/Invoke）。C# 绑定取自官方 Unity 插件的 `MjBindings.cs`，**版本必须与 DLL 严格一致**；构建时校验 SHA256，启动时用 `mj_version()` 自检 |
| 电路耦合 | ngspice 共享库 `ngspice.dll` 锁步：反电动势作为 `external` 源，经 `ngSpice_Init_Sync` 与 MuJoCo 步长对齐；`τ = Kt·i` 写回执行器。缺少 DLL 时退回内置电枢 ODE，并标为"近似模型"。现有 `ngspice_con` 批处理保留为权威校核 |
| AI | 新增 `IModelProvider` 接口，提供三个适配器：OpenAI 兼容（现有）、Gemini 原生、Claude 原生，统一改用**原生工具调用**。密钥不写入工程文件；测试只用 mock 回放 |
| 渲染 | 沿用 WPF HelixToolkit |

## 3. 当前进度

- **已完成并通过 `Build` + `Mcp` + `Mock` 全层回归**：
  - **里程碑 3.1（积木构建器）**：
    - `src/Core/BlockAssembly.cs`：20 mm 网格、24 向离散朝向（`BlockOrientation`）、17 种 SI 工程零件（结构件 / 驱动与关节 / 电气与控制，精确 65 mm / 90 mm 轮径）、三维导线与输入绑定、并查集连通刚体编译 `ToMjcf()`、`Summarize()` 工程检查。
    - `src/Core/Project.cs`：新增可选字段 `blocks` 并接入校验，100% 兼容旧 `.efproj`。
    - `src/Desktop/Forge3DView.cs` + `Preview3D.cs` + `Workspace.Features.cs`：围城式点面吸附、绿/红幽灵预览、R/F 旋转、M 镜像、撤销/重做、实时工程摘要、MJCF 导出。
  - **里程碑 3.4（AI 深度融合）**：
    - `src/Core/ModelProviders.cs`：`IModelProvider` 统一封装 OpenAI 兼容、Gemini 原生、Claude 原生三协议的**原生工具调用**。
    - `src/Core/BlockAgent.cs`：7 个积木原生工具、副本草稿构建与物理驱动力矩估算 `EstimateDrive`。
    - `Forge3DView.cs` 右侧「AI 副驾」面板：文字生成草稿 → 3D 幽灵预览 → 确认应用 / 撤销。
    - `src/Cli/Program.cs` 与 `mcp/server.mjs`：新增积木目录、放置、接线、MJCF 导出、MuJoCo 探测、AI 构建命令与 MCP 工具。
  - **里程碑 3.0（MuJoCo 动态桥接骨架）**：
    - `src/Core/MuJoCoRuntime.cs`：动态 `LoadLibrary` / `GetProcAddress` 加载 `mujoco.dll`，支持 `Probe()`（`mj_version()`）与 `StepMjcf()`（真实 `mj_loadXML` + `mj_step`），无 DLL 时不崩溃、不冒充结果。
- **尚未验证**：
  - 真实 `mujoco.dll` 步进（待放入 `third_party/mujoco/bin/mujoco.dll`）；
  - Desktop UI 真实鼠标交互测试（`NOT-RUN`）。

## 4. 下一步（按顺序）

1. **3.1 续**：
   - 在 `Project` 上加可选字段 `blocks`（`Project.cs` 有用户未提交改动，**只追加，不改动已有内容**）。
   - CLI 增加 `blocks-demo` / `export-mjcf`，`Verify.cs` 增加积木回归测试。
   - 修正车轮直径；用并查集只合并真正连通的积木；让 24 向朝向生效。
2. **3.1 界面**：在 `Preview3D` 旁新增 Forge3D 视图，实现 Helix 命中检测 → 吸附面 → 幽灵预览 → 单击放置，以及旋转、删除、撤销。
3. **3.0 依赖验证**（需要用户先下载）：
   - MuJoCo Windows x64 发行包，放到 `third_party/`；
   - ngspice 共享库包，版本与现有 `ngspice_con` 一致。

   然后用 P/Invoke 加载 `DemoCar().ToMjcf()`，跑 1 s 并读回位姿。
4. 之后依次推进 3.2 实时运行 → 3.3 电气锁步与校核 → 3.4 AI 接入层与积木工具 → 3.5 AI 副驾 → 3.6 双视图同步与工程输出。

## 5. 仓库约定（务必遵守）

- 先读 `AGENTS.md`，按任务打开对应的 `skills/<名称>/SKILL.md`；开始前运行 `scripts/agent/doctor.ps1`。
- 项目是 C# / .NET Framework 4.x，由 `csc` 编译，**只能用 C# 5 语法**（不能用字符串插值、`?.`、表达式体成员）。构建命令：`build.ps1 -NgspiceRoot <Spice64>`。
- 工作区有 47 个文件存在用户未提交改动。不要回退，不要全仓暂存；提交时只暂存本任务相关的文件。
- 不自动安装依赖，不调用付费模型；没做过界面测试时，不要把静态检查或 CLI 验证说成界面测试。
- 仓库位于沙箱之外，Agent 执行命令时需要用户授权的沙箱外访问。
