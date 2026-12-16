# Blender 可选三维建模后端

ElectroForge 通过可选的 `electroforge.blender` 插件（`IElectroForgePlugin`，`ApiVersion = 1`）将本地 Blender 后台模式接入工程核心、桌面端、内置多模态 Agent、CLI 与 MCP 服务。**未安装或未配置 Blender 时，所有原有电路仿真、3D 积木搭建、照片识别装配与 MuJoCo 试跑均可正常工作。**

---

## 1. 架构与安全边界

- **复用现有插件与装配模型**：`BlenderPlugin` 实现 `IElectroForgePlugin`，在桌面启动时按 `BlenderPlugin.Find() != null` 条件注册；生成的三角网格保存在 `BlockInstance.VisualMesh`（`.efproj` 可直接持久化），物理质量、碰撞边界与电气拓扑仍以标准块和 MuJoCo/ngspice 参数为准。
- **声明式实体边界**：内置脚本 `src/Core/blender.py`（随 `ElectroForge.Core.dll` 嵌入）以 `--background --factory-startup --disable-autoexec` 运行，只接受 1–16 个 `Solid` 参数（`box` / `cylinder` / `sphere`），不执行模型提供的任意 Python 代码。
- **副本隔离**：CLI 与 MCP 建模工具绝不覆盖输入 `.efproj`，而是将 `model.efproj`、`model.obj`、`model.blend`、`parts.json` 与 Cycles 渲染的 `preview.png` 输出到独立新建目录；内置 Agent 则写入待确认草稿，用户点击「应用草稿」后才进入工作区。

---

## 2. Blender 路径检测与手动配置

`BlenderPlugin.GetStatus()` / `BlenderPlugin.Find()` 按以下优先级定位 `blender.exe`（支持官方安装版与免安装便携版）：

| 优先级 | 来源 (`source`) | 说明 |
| --- | --- | --- |
| 1 | `env` | 环境变量 `ELECTROFORGE_BLENDER`（可传 `blender.exe` 完整路径或包含它的目录）。若设置了无效路径则直接报不可用，不静默回退。 |
| 2 | `config` | 本地配置文件 `%LocalAppData%\ElectroForge\blender.txt`，由 CLI `blender-config` 或桌面菜单写入。 |
| 3 | `auto` | 自动扫描程序目录 `Blender\` / `..\Blender\`、`PATH` 环境变量以及 `C:\Program Files\Blender Foundation\Blender *`。 |
| 4 | `none` | 未找到可用 Blender；原有工程与仿真功能不受影响。 |

手动配置方式：

```powershell
# 方式 A：环境变量（适合临时指定免安装版目录或 exe）
$env:ELECTROFORGE_BLENDER = 'D:\Portable\blender-4.5.17-windows-x64\blender.exe'

# 方式 B：CLI 持久化配置（传 blender.exe 或所在目录；--clear 可清除）
./tools/ElectroForge.Cli.exe blender-config "D:\Portable\blender-4.5.17-windows-x64"
./tools/ElectroForge.Cli.exe blender-status
```

桌面端也可在 Forge3D 工具栏 **更多 ▾ → 设置 Blender 路径…** 中直接选择 `blender.exe`。

---

## 3. 声明式实体格式 (`Solid[]`)

坐标单位为米（SI），相对于目标积木局部中心，欧拉角单位为弧度：

```json
[
  { "shape": "box", "size": [0.06, 0.04, 0.02], "center": [0, 0, 0] },
  { "shape": "cylinder", "size": [0.006, 0.006, 0.012], "center": [0.02, 0.01, 0.016], "rotation": [0, 0, 0] }
]
```

- `shape`：`box`、`cylinder`、`sphere`
- `size`：三元组 `[x, y, z]`，范围 `0.0001–5` 米
- `center`：三元组 `[x, y, z]`，范围 `±5` 米
- `rotation`（可选）：欧拉角 `[rx, ry, rz]`（弧度）

---

## 4. CLI 调用接口与示例

```powershell
# 1) 检测 Blender 可用性与来源
./tools/ElectroForge.Cli.exe blender-status

# 2) 独立三维建模、Cycles 预览渲染与 OBJ/blend 导出
./tools/ElectroForge.Cli.exe blender-render ./examples/blender-parts.json ./outputs/blender-work

# 3) 基于现有工程零件建模（或修正后导回新工程副本 model.efproj）
./tools/ElectroForge.Cli.exe blender-model ./car.efproj "<blockId>" ./examples/blender-parts.json ./outputs/blender-work

# 4) 将生成后的 model.efproj 导回 ElectroForge 三维工作区继续装配与仿真
./tools/ElectroForge.Cli.exe blocks-place ./outputs/blender-work/<dir>/model.efproj ./car-assembled.efproj ballast_500g 1 1 3 0
./tools/ElectroForge.Cli.exe blocks-sync ./car-assembled.efproj ./car-synced.efproj
./tools/ElectroForge.Cli.exe blocks-run ./car-assembled.efproj 1.2 1.0 0.0

# 5) 结合照片触发内置多模态 Agent（先看照片建模，再看 preview.png 自检修正）
./tools/ElectroForge.Cli.exe ai-build-blocks ./car.efproj ./car-ai.efproj openai https://api.openai.com/v1/chat/completions gpt-4o-mini "参考照片用 Blender 优化电池与外壳外观" OPENAI_API_KEY ./photo.png
```

---

## 5. MCP 工具（供 Codex / Gemini 等外部 Agent 直接调用）

通过 [server.mjs](../mcp/server.mjs) 暴露，**无需配置 ElectroForge 内置大模型**：

| MCP 工具 | 参数 | 返回内容 |
| --- | --- | --- |
| `blender_status` | `{}` | `{ available, source }`（不启动 Blender，不泄露宿主机路径） |
| `blender_render` | `{ parts }` | `structuredContent` 返回相对工作区的 `model.obj`、`model.blend`、`parts.json`、`preview.png`，`content` 同时附带 PNG 图像供外部多模态 Agent 视觉检查 |
| `blender_model` | `{ project, blockId, parts }` | 替换指定 `blockId` 的视觉网格并导出 `model.efproj`、`model.obj`、`model.blend`、`parts.json`、`preview.png`（附 PNG 图像）。对比照片或预览图发现偏差后，可直接对返回的 `model.efproj` 再次调用 `blender_model` 进行修正 |

典型外部 Agent 闭环（照片 → 装配 → Blender 建模/预览修正 → 导回三维工作区仿真）：

1. 调用 `photo_match_parts` 与 `photo_confirm_and_assemble` 生成初始 `car.efproj`；
2. 调用 `inspect_block_assembly` 获取目标零件的 `blockId`；
3. 调用 `blender_model`（传入 `project: "car.efproj"`, `blockId`, `parts`），直接读取返回的 `preview.png` 图像；
4. 若比例或位置与照片不符，以返回的 `model.efproj` 作为 `project` 再次调用 `blender_model` 修正；
5. 将最终 `model.efproj` 传入 `place_block`、`wire_blocks`、`sync_blocks_to_circuit`、`export_mjcf` 或 `run_blocks_simulation` 继续在 ElectroForge 三维工作区装配和仿真。

---

## 6. 桌面端与内置多模态 Agent 闭环

1. 在 Forge3D 工具栏点击 **照片匹配装配…**，完成零件识别与人工确认；
2. 在右侧 AI 副驾输入框描述需要细化的零件（包含「Blender」「照片」或「建模」关键字），点击 **AI 生成草稿** 并确认附带上次照片；
3. 模型自动调用 `blender_model`，ElectroForge 将渲染得到的 `preview.png` 传回当前多模态模型（支持 OpenAI、Gemini、Claude 原生图像与工具格式）进行检查与二次修正；
4. 草稿就绪后点击 **应用草稿**，Blender 三维外观即导回当前 3D 视口并随 `.efproj` 保存。
