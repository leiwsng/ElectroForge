# ElectroForge Agent Skills 中文说明

## 日常使用

把项目目录交给 Codex、Gemini 或其他能读文件/执行命令的编程 Agent。根 AGENTS.md 是轻量任务索引，GEMINI.md 引导 Gemini 读取同一份约定；正文统一放在 skills/，不需要为不同模型复制一套。

直接说：

> 按 AGENTS.md 的路由检查“放置电源后端子自动接地”的问题。先最小复现，再修复，再运行相关回归；保留其他未提交修改，不重构。

> 使用 skills/ef-circuit-validation/SKILL.md 验证 RC 瞬态和 AC 截止频率，给出公式、数值误差及真实 ngspice 证据。

> 使用 skills/ef-engineering-ux/SKILL.md 实际启动新构建，体验放置、连线、仿真、探针、保存流程，只报告问题；桌面工具不可用就标记阻塞。

技能只定义方法，不授予额外工具权限。建立体系不代表已经修复现有软件。

## 技能选择

| 技能 | 用途 |
| --- | --- |
| ef-circuit-validation | 电路拓扑、数值、单位、波形、SPICE |
| ef-engineering-ux | 桌面工程交互与真实 UI 验收 |
| ef-plugin-architecture | 插件 API、设备包与嵌入边界 |
| ef-agent-integration | 模型、MCP、草稿与验证闭环 |
| ef-regression | 按修改风险选择测试层 |
| ef-systematic-debugging | 复现与根因定位 |
| ef-test-driven-development | 关键行为的失败断言、最小修复及回归 |
| verification-before-completion | 完成前核对实际证据（第三方 MIT） |

## 可运行入口

在项目根目录 PowerShell 执行：

```powershell
./scripts/agent/doctor.ps1
node ./scripts/agent/check-skills.mjs
./scripts/agent/verify.ps1 -Layer Build -NgspiceRoot 'C:/path/to/Spice64'
./scripts/agent/verify.ps1 -Layer Mcp
./scripts/agent/verify.ps1 -Layer Mock
```

Spice64 必须包含 bin/ngspice_con.exe、docs/COPYING、docs/AUTHORS、share/ngspice/scripts/spinit 和 lib/ngspice。不能仅传已打包的 solver/bin；这里的路径需要换成本机实际解压目录。脚本不会替你下载任何软件。

Build 调用已有 build.ps1：从当前源码编译桌面、Core、CLI、SDK，并运行 tests/Verify.cs 的真实 ngspice 数值测试。输出固定到 outputs/agent-skills-check；此目录不是最终发布包。原构建还会使用共享 work/verify-v01，不能并行构建。

Mcp 使用新构建 CLI 执行 mcp/verify.mjs；依赖缺失时先审查 lock，再自行执行 npm.cmd --prefix mcp ci。Mock 使用 tests/mock-model.mjs，只访问本机回环，不消耗在线模型额度，但需要宿主允许本机 TCP。All 顺序执行 Build、Mcp、Mock，一层失败即停止并返回非零。

源码指纹包含未跟踪源文件；源码变化后 Mcp/Mock 会拒绝旧构建。Mock 另校验共享 Verify.exe 未被其他构建覆盖。指纹不是可重现构建或完整供应链证明。依赖、求解器和系统变化后也应重建。

日志在 work/agent-skills，默认不进入 Git；分享日志前去除机器路径与任何敏感信息。脚本恢复临时环境变量，失败不静默通过。UI 验收单独看 DESKTOP_QA.md。

## 上下文与 Token

每次先读根索引；通常只加载一个技能，涉及多层时再增读。先定位方法/断言再读文件片段；不要把整份源码、路线图、日志或波形每轮发给模型。日志先报告失败段，再按需取上下文。模型请求有明确轮数、输出上限和超时。不要为小改动启用整套多 Agent 框架。

## 跨 Agent 与维护

项目级技能是纯 SKILL.md，不依赖 slash command、MCP 自动安装或个人账号。当前采用按路径读取以适应受限环境；不承诺在任何客户端自动出现在技能菜单中。未来迁移到标准 .agents/skills 时先解决受保护模板，再保持唯一来源，避免两份正文漂移。

新增技能使用 name/description frontmatter，名称小写加连字符，正文控制在 500 行以内（当前均很短），必要的大型资料另放 references 并明确加载时机。当前技能没有必需的外部引用脚本。

变更后审查内容，更新 skills/skills-lock.json 对应文件 hash，再运行 check-skills.mjs；不要自动信任新版本。同名技能优先更新，不重复安装。撤销本次体系可以回退本次独立提交，或显式移除其文件；不要回退用户其他软件改动。

现有能力与安全审查见 SECURITY_REVIEW.zh-CN.md，实测结果和限制见 VALIDATION.zh-CN.md。
