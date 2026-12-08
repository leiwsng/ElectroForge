---
name: ef-plugin-architecture
description: "开发或审查 ElectroForge 插件 API、设备包、求解器、格式和嵌入边界时加载。"
---

# ef-plugin-architecture

1. 阅读 docs/PLUGIN_API.md、src/Core/Plugins.cs（若路径变化先查找 IElectroForgePlugin）、PluginCatalog.cs 和任务对应实现。以当前 API 为准，不凭长期路线图假定功能已实现。
2. 明确扩展点、ApiVersion、稳定 ID、注册/禁用生命周期、所有权、错误传播与向后兼容。保持 Core 可独立用于 CLI/MCP/其他宿主，不引入 Desktop 依赖。
3. 复用现有接口和 examples/workshop/Workshop.cs。新增抽象前先证明现有扩展点不足；本次任务无明确授权不得迁移插件体系。
4. 把 DLL 看作进程内完全信任代码，不能声称禁用即卸载或沙箱隔离。检查设备包路径、大小、schema、哈希及固定证书指纹；签名不等于代码安全。
5. 插件不可支持的分析必须显式失败，不能静默退回求解器或生成虚假结果。审查网络、文件、进程和模型工具边界。
6. 在临时目录验证正常插件、版本不符、重复 ID、损坏包、错误签名、路径越界和禁用后的注册行为；复用 tests/Verify.cs 中现有覆盖，只补关键缺口。
7. 按需运行 ef-regression；记录 API 兼容性与第三方许可证，变更行为时同步对应 API 文档。
