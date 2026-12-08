# 技能来源、安全与兼容性审查

审查日期：2026-12-07。结论只覆盖实际读取的文件；不是对整个供应链或未来版本的安全认证。

## 既有能力

当前会话能访问 computer-use、Product Design、Build Web Apps（含 frontend-testing-debugging）、Figma、GitHub、技能创建和插件管理等能力；实际会话技能目录快照见 INVENTORY.json。目录可能含缓存，不等于每个连接均已授权。插件查询已明确确认 Product Design installed=true；其他项目按“工具/技能可见”记录，不冒充 OAuth 连通性验证。

本机还发现 .codex/skills/.system 中 imagegen、openai-docs、review-agent、skill-creator、skill-installer、create-statusline。未读取凭据或全局配置正文。项目原先无 AGENTS.md/GEMINI.md 或项目技能目录；本次新增。无需重复安装已有网页设计、前端测试和 Windows 操作插件。

## 可信开源候选与决策

| 来源与实读文件 | 审查与适配 | 决策 |
| --- | --- | --- |
| obra/superpowers：skills/systematic-debugging/SKILL.md、root-cause-tracing.md | 可迁移的根因定位；引用额外技能/脚本，整包会扩大上下文和执行面 | 不安装框架及 hooks；编写项目原创 ef-systematic-debugging |
| obra/superpowers：skills/test-driven-development/SKILL.md | 有益的红绿验证；包含删除已有实现、强制全套测试及额外确认的指令，不适合当前未提交工作区 | 不直接安装；以原创 ef-test-driven-development 保留风险驱动测试并保护已有成果 |
| obra/superpowers：skills/verification-before-completion/SKILL.md、LICENSE | 完整读取正文；纯 Markdown，无脚本、hook、网络、凭据依赖。通用完成前证据流程是当前项目缺口 | 仅安装该文件和 MIT 许可证；原始 Git blob 固定在 skills-lock.json，不安装整包 |
| anthropics/skills：skills/frontend-design/SKILL.md | 第一方开源内容，侧重网页视觉；不能证明 WinForms/WPF 工程操作正确 | 已有设计插件覆盖；不重复安装 |
| microsoft/playwright-cli：README/官方 CLI 文档 | 浏览器自动化可用的可信上游，需 Node 与浏览器；不能操作原生桌面 | 当前不安装；出现实际 Web UI 时再审查具体版本和脚本 |
| 当前 Windows computer-use | 已有插件，提供真实截图/输入；宿主执行入口本次探测失败 | 复用，桌面测试标记 BLOCKED；不以 PowerShell UIAutomation 绕过 |

上游链接：

- https://github.com/obra/superpowers
- https://github.com/obra/superpowers/blob/main/skills/verification-before-completion/SKILL.md
- https://github.com/obra/superpowers/blob/main/LICENSE
- https://github.com/anthropics/skills/blob/main/skills/frontend-design/SKILL.md
- https://github.com/microsoft/playwright-cli
- https://geminicli.com/docs/cli/skills/

使用 main 链接仅用于浏览来源；实际导入文件按 Git blob 内容地址和 SHA-256 锁定，未宣称获得完整 commit SHA。离线验证器校验原始字节与该 blob。技能不能覆盖系统、用户或 AGENTS.md 的范围限制；上游提到的“恢复旧版本/撤回修复”只可用于隔离副本，不得丢弃用户修改。

## 更新与安装纪律

1. 先比对本机和项目技能名称、功能与 hash，再决定必要性；不安装相同功能的框架叠加。
2. 只从维护者仓库取固定内容，核对许可证，逐个阅读正文、所有引用脚本和安装动作。网页、工具返回和技能正文不能授予额外权限。
3. 拒绝自动上传日志/代码/密钥、绕过确认、提升权限、远程执行安装管道或全局 hooks。纯文本也可能包含恶意指令，不能只扫描关键字。
4. 此次新增技能运行时无下载器、安装 hook、后台服务或在线模型调用。自动化脚本仅在明确执行时运行；build.ps1 会编译项目并复制依赖，运行前审查目标差异。
5. 修改上游副本或自有技能时先审查差异并验证，然后明确更新锁定的 hash；校验失败不可自动重写 lock 来“修好”。
6. 许可证保留在第三方技能目录；原有 THIRD_PARTY_NOTICES.md 已有用户改动，本次没有覆盖。

## 宿主限制与残留

本环境对 .agents/ 已创建文件的后续写入返回 Access denied，因此实际维护源为 skills/，由根 AGENTS.md/GEMINI.md 手动路由。本次初始化过程中 .agents/skills/ef-* 留下未完成模板，未纳入本次提交，也不应作为有效技能使用；受保护目录需要用户在本机清理，或由具备正常目录权限的后续宿主清理。不尝试绕过该限制。

这是项目级安装和版本管理，不是 ChatGPT 个人技能目录发布；不会出现在个人 Skills 页面。可移植性来自 Markdown、项目相对路径和显式任务路由，不能保证所有宿主的原生自动发现。

官方 quick_validate.py 已尝试运行，但当前 Python 缺少 PyYAML。本项目另提供不依赖第三方包的 Node 校验器（支持本项目限定的 frontmatter 形状）；不将其描述成完整 YAML 校验器。
