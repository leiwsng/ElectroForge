---
name: ef-regression
description: "为 ElectroForge 代码修改选择并执行构建、数值、MCP、模型回环与桌面回归；发布验收也使用。"
---

# ef-regression

1. 先看 git status 和差异，保留用户现有修改；读取 docs/agents/USAGE.zh-CN.md 的命令和 docs/agents/DESKTOP_QA.md 中相关案例。
2. 运行 scripts/agent/doctor.ps1 检查依赖。只对本次需求执行必要层级：Core/求解器→Build；MCP→Build+Mcp；模型→Build+Mock；Desktop→Build+真实桌面流程；跨层或发布→全部适用层。
3. Build 必须从当前源码编译，输出到 outputs/agent-skills-check；现有 build.ps1 还会写 work/verify-v01，因此不能并行运行构建。不要把旧 exe 的通过视为当前源码通过。
4. 用 scripts/agent/verify.ps1 指定 Layer 和 NgspiceRoot。每层保存命令、时间、退出码与完整日志到 work/agent-skills；不自动安装依赖或调用在线模型。
5. 区分 PASS / FAIL / BLOCKED / NOT-RUN；检查退出码、实际断言及错误输出。通过部分测试不等于整个软件正确。
6. 修复 bug 时执行原失败场景和相邻正常路径；接口或拓扑变化运行相关端到端层。纯说明修改只做结构/链接验证，不强行运行全套软件。
7. 提交前只暂存本次文件，用 git diff --cached 检查；不要 git add .，不要覆盖用户工作。报告未解决的既有失败及验证限制。
