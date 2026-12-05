# ElectroForge

ElectroForge 是独立开发的简体中文 Windows 电路工作台。这个本地预览版使用 WinForms 构建原生窗口，通过 ngspice 运行真实电路仿真。长期功能以 [ROADMAP.md](ROADMAP.md) 为基线。

## 打开软件

双击 `outputs/ElectroForge/ElectroForge.exe`。把同目录的 `solver` 文件夹随程序一起保留。Windows 使用本机安装的 .NET Framework 4.5 或更新版本。

- 首次启动会打开 5 V 电阻分压示例。点击 **运行仿真** 或按 F5，查看直流工作点。
- 通过元件表编辑位号、端子网络和 SI 数值。双击单元格即可编辑。同名网络相连，`0` 是参考地。新建或导入工程后可以保存为 `.efproj`。
- 通过 **示例 → RC 电容充电 → 载入示例** 查看瞬态波形，结果可以导出 CSV。电阻、电容、电感和理想电压源为当前支持的元件类型；电路连接图采用按网络对齐的布局。

## 本地构建

从 [ngspice 官方发布](https://sourceforge.net/projects/ngspice/files/ng-spice-rework/47/) 解压 Windows x64 包。下面的命令传入解压后的 `Spice64` 目录。构建使用 Windows 随系统提供的 C# 编译器，并对打包候选执行解析解回归。

~~~powershell
./build.ps1 -NgspiceRoot '实际安装路径/Spice64'
~~~

桌面和 CLI 复用 `src/Core` 的工程类型、校验以及求解器适配接口。CLI 输出真实的机器可读结果，可从其他程序启动。命令在程序目录运行。

~~~powershell
./tools/ElectroForge.Cli.exe sample divider ./divider.efproj
./tools/ElectroForge.Cli.exe validate ./divider.efproj
./tools/ElectroForge.Cli.exe simulate ./divider.efproj op
~~~

`.efproj` 是 UTF-8 JSON。工程级 `schemaVersion`、`id`、`name`、`parts` 与瞬态的时长和步长被持久化。元件记录具有稳定 ID、类型、位号、两端网络和 SI 数值。更改位号与端子不会重新分配元件 ID。`ISolver` 定义可替换的无界面求解入口。

后续阶段包括落点和导线的自由布局、设备封装、Agent、测量诊断、MCP 和三维装配。参见 [路线图](ROADMAP.md) 与 [第三方许可](THIRD_PARTY_NOTICES.md)。
