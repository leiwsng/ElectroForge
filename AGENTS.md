# ElectroForge Agent 开发约定

保持现有架构和用户未提交改动，只实现当前需求。本项目是 Windows C#/.NET Framework 桌面软件，使用真实 ngspice；不要假定存在 Web 应用或 dotnet test 入口。

## 按需加载

任务开始只读此索引和必要源码；每个子任务先打开一个对应 SKILL.md，跨层时再增读。不要一次加载所有技能、路线图和日志。以下 skills/ 是唯一维护来源。

| 当前任务 | 技能路径 |
| --- | --- |
| 电路、波形、探针、网表 | skills/ef-circuit-validation/SKILL.md |
| 原理图与桌面交互 | skills/ef-engineering-ux/SKILL.md |
| 插件、求解器、设备包、嵌入 | skills/ef-plugin-architecture/SKILL.md |
| MCP、模型、工程草稿事务 | skills/ef-agent-integration/SKILL.md |
| 构建、回归、验收 | skills/ef-regression/SKILL.md |
| bug 根因定位 | skills/ef-systematic-debugging/SKILL.md |
| 关键行为的测试先行 | skills/ef-test-driven-development/SKILL.md |
| 宣称修复或通过之前 | skills/verification-before-completion/SKILL.md |

先运行 scripts/agent/doctor.ps1。命令见 docs/agents/USAGE.zh-CN.md；实际桌面操作时再读 docs/agents/DESKTOP_QA.md。工具失败标记 BLOCKED，禁止将静态检查或 CLI 验证说成界面测试。

不要自动安装依赖、调用在线付费模型、全仓暂存或重构。提交前检查差异，只暂存本任务文件。
本环境 .agents/ 受保护；其中初始化遗留的 TODO 模板不是有效技能，不应加载或安装。手动按上述 skills/ 路径读取即可，不依赖宿主自动发现。
