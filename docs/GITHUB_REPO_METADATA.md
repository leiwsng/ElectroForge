# GitHub Repository About & Topics Metadata

仓库地址：`https://github.com/leiwsng/ElectroForge`

## About Description（≤ 350 字符，直接粘贴至 GitHub 仓库右上角 About）

- **中英双语版（推荐）**：
  `Open-source Windows 2D SPICE circuit workbench & 3D MuJoCo electromechanical co-simulation sandbox powered by real ngspice 47 + MuJoCo 4.1.0, virtual instruments, closed-loop sensors/power stages, CLI & MCP for AI agents. | 开源 2D 电路工作台与 3D 机电联合仿真沙盒。`

- **简洁英文版**：
  `Open-source 2D SPICE circuit workbench & 3D MuJoCo electromechanical sandbox (ngspice 47 + MuJoCo 4.1.0) with real-time power/sensor closed-loop coupling, virtual instruments, KiCad 9 symbols, CLI & MCP.`

## Topics 标签（建议填入 10–14 个）

`electromechanical` `spice-simulator` `ngspice` `mujoco` `circuit-simulator` `eda` `robotics-simulation` `mechatronics` `kicad` `mcp` `ai-agents` `csharp` `windows` `oscilloscope`

## 一键应用命令（方式一：GitHub CLI `gh`；方式二：无 `gh` 时直接用 `$env:GITHUB_TOKEN` 调 REST API）

```powershell
# 方式一：已安装 gh 并登录后
gh repo edit leiwsng/ElectroForge `
  --description "Open-source 2D SPICE circuit workbench (in-process libngspice 47) & 3D MuJoCo electromechanical sandbox with real-time PWM/PID/Script/Stepper closed-loop control, CLI & MCP." `
  --add-topic electromechanical --add-topic spice-simulator --add-topic ngspice --add-topic mujoco `
  --add-topic circuit-simulator --add-topic eda --add-topic robotics-simulation --add-topic mechatronics `
  --add-topic kicad --add-topic mcp --add-topic ai-agents --add-topic csharp --add-topic windows

# 方式二：无需安装 gh，设置具备 repo 权限的 GITHUB_TOKEN 后直接执行
$h = @{ Authorization = "Bearer $env:GITHUB_TOKEN"; Accept = "application/vnd.github+json" }
Invoke-RestMethod -Method Patch -Uri 'https://api.github.com/repos/leiwsng/ElectroForge' -Headers $h -ContentType 'application/json' -Body (@{
  description = 'Open-source 2D SPICE circuit workbench (in-process libngspice 47) & 3D MuJoCo electromechanical sandbox with real-time PWM/PID/Script/Stepper closed-loop control, CLI & MCP.'
} | ConvertTo-Json)
Invoke-RestMethod -Method Put -Uri 'https://api.github.com/repos/leiwsng/ElectroForge/topics' -Headers $h -ContentType 'application/json' -Body (@{
  names = @('electromechanical','spice-simulator','ngspice','mujoco','circuit-simulator','eda','robotics-simulation','mechatronics','kicad','mcp','ai-agents','csharp','windows','oscilloscope')
} | ConvertTo-Json)
```
