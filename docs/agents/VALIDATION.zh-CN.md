# 本次验证记录

日期：2026-12-07（北京时间）。没有修改产品源码、测试断言或既有文档，没有为通过测试扩大容差，没有调用线上模型。

| 项目 | 结果 | 实际证据与范围 |
| --- | --- | --- |
| 技能结构、任务索引、支持文件、锁定字节 | PASS | node scripts/agent/check-skills.mjs：8 个技能；上游 SKILL.md 与 LICENSE 的 Git blob 校验通过 |
| PowerShell 语法 | PASS | 使用 PowerShell AST 解析新增脚本 |
| 当前源码构建与数值回归 | PASS | verify.ps1 -Layer Build；分压 2.5 V，RC 1 ms 约 3.16060039 V，截止频率 159.154943 Hz / −45°，以及原有拓扑、器件、故障诊断等断言通过 |
| MCP 回归 | PASS | verify.ps1 -Layer Mcp；stdio、真实求解读数、接线、模块、风扇组装和工作区边界通过 |
| 模型回环 | BLOCKED | All 测试中的 Mock 层失败：.NET SocketException，连接 127.0.0.1 被环境访问权限阻止；不是测试通过，也不能判断在线供应商兼容性 |
| 实际桌面操作 | BLOCKED | Windows 控制入口返回 Managed execution requires a usable CODEX_CLI_PATH，未成功启动/操作测试窗口 |
| 官方 quick_validate.py | BLOCKED | 可用 Python 缺少 PyYAML；另提供项目限定 frontmatter 的零依赖 Node 校验，未冒充官方完整 YAML 验证 |
| 本地 Git 提交 | BLOCKED | 精确暂存新文件时 .git/index.lock 创建被拒绝；未能创建提交，未暂存原有改动，未 push |
| 标准 .agents 自动发现 | BLOCKED | 初始化后该目录后续写入 Access denied；未完成模板保留在未跟踪目录，根索引指向可维护的 skills/ |

## 可复现命令

本次使用已存在的完整求解器源目录 work/review-6387a8df/input-solver。该路径是本机临时资料，不属于可移植依赖；其他机器应提供自己的官方 Spice64 目录。

```powershell
./scripts/agent/doctor.ps1
node ./scripts/agent/check-skills.mjs
./scripts/agent/verify.ps1 -Layer Build -NgspiceRoot work/review-6387a8df/input-solver
./scripts/agent/verify.ps1 -Layer Mcp
```

完整日志在 work/agent-skills；All 的首轮记录包含 Mock 阻塞，最终 Build/Mcp 记录验证了新增源码指纹检查。未执行发布、推送、产品 bug 修复或重构。

## 尚需宿主条件

1. 正常可写的 Git 索引：在本机终端运行 ./scripts/agent/commit-skills.ps1 -CheckOnly 预览，再去掉 -CheckOnly 创建仅含本次新增体系的提交。脚本先检查无关已暂存文件，不会全仓暂存或自动推送。当前仓库未配置远端，不能声称已同步到 GitHub。
2. 正常工作的原生桌面控制入口：恢复后按 DESKTOP_QA.md 操作并补证据。没有实际运行 UI 之前不能承诺 Agent 已能完成鼠标操作闭环。
3. 允许本机回环 TCP 的测试宿主：重新运行 Mock；不要通过关闭安全防护绕过限制。
4. 可维护的标准技能目录：本机清理 .agents/skills/ef-* 未完成模板后，若需要原生发现，再由正常权限宿主迁移 skills/；当前手动任务路由已经可用。

原有未提交产品改动仍在工作区，未替用户盲目提交；本次所有可用新增文件均已落盘，但受到 Git 写入限制，尚未完成版本提交。
