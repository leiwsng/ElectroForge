<#
.SYNOPSIS
    构建并打包开箱即用的 ElectroForge Windows x64 便携发布包（含 SHA256SUMS.txt 与 RELEASE_NOTES.md）。
.EXAMPLE
    .\scripts\package-release.ps1 -Version 0.2.0 -NgspiceRoot .\work\ngspice-root
#>
[CmdletBinding()]
param(
    [string]$Version = '0.3.1',
    [string]$NgspiceRoot = '',
    [switch]$IncludeMuJoCo = $true
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrWhiteSpace($NgspiceRoot)) {
    foreach ($cand in @(
        (Join-Path $root 'third_party\ngspice\Spice64'),
        (Join-Path $root 'work\ngspice-root')
    )) {
        if (Test-Path -LiteralPath (Join-Path $cand 'bin\ngspice_con.exe')) {
            $NgspiceRoot = $cand
            break
        }
    }
}
if ([string]::IsNullOrWhiteSpace($NgspiceRoot)) {
    throw '未找到 ngspice 47 Spice64 目录。请先运行 .\scripts\setup-deps.ps1 或指定 -NgspiceRoot。'
}

$releaseDir = Join-Path $root 'outputs\releases'
$stageName = "ElectroForge-v$Version-win-x64-portable"
$stageDir = Join-Path $releaseDir $stageName
$zipPath = Join-Path $releaseDir ($stageName + '.zip')
New-Item -ItemType Directory -Force -Path $releaseDir | Out-Null
if (Test-Path -LiteralPath $stageDir) { Remove-Item -Recurse -Force -LiteralPath $stageDir }
if (Test-Path -LiteralPath $zipPath) { Remove-Item -Force -LiteralPath $zipPath }

Write-Host "[1/4] 从源码编译并运行全量数值与物理回归..." -ForegroundColor Cyan
& (Join-Path $root 'build.ps1') -NgspiceRoot $NgspiceRoot -OutputDirectory $stageDir
if ($LASTEXITCODE -ne 0) { throw 'build.ps1 构建失败。' }

if ($IncludeMuJoCo) {
    $mjDll = Join-Path $root 'third_party\mujoco\bin\mujoco.dll'
    if (Test-Path -LiteralPath $mjDll) {
        Write-Host "[2/4] 随包集成 MuJoCo 4.1.0 运行库 (mujoco.dll)..." -ForegroundColor Cyan
        Copy-Item -LiteralPath $mjDll -Destination (Join-Path $stageDir 'mujoco.dll') -Force
        Copy-Item -LiteralPath $mjDll -Destination (Join-Path $stageDir 'tools\mujoco.dll') -Force
        $mjLic = Join-Path $root 'third_party\mujoco\LICENSE'
        if (Test-Path -LiteralPath $mjLic) {
            Copy-Item -LiteralPath $mjLic -Destination (Join-Path $stageDir 'MuJoCo-LICENSE.txt') -Force
        }
    } else {
        Write-Warning "未检测到 $mjDll，本包仅包含 2D ngspice 电路引擎；用户可运行 scripts/setup-deps.ps1 补齐 3D MuJoCo 物理运行库。"
    }
}

Write-Host "[3/4] 打包便携 ZIP 与生成 SHA-256 校验清单..." -ForegroundColor Cyan
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($stageDir, $zipPath, [IO.Compression.CompressionLevel]::Optimal, $true)

$zipHash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash
$exeHash = (Get-FileHash -LiteralPath (Join-Path $stageDir 'ElectroForge.exe') -Algorithm SHA256).Hash
$cliHash = (Get-FileHash -LiteralPath (Join-Path $stageDir 'tools\ElectroForge.Cli.exe') -Algorithm SHA256).Hash
$sumsPath = Join-Path $releaseDir 'SHA256SUMS.txt'
@(
    "$zipHash  $stageName.zip"
    "$exeHash  $stageName/ElectroForge.exe"
    "$cliHash  $stageName/tools/ElectroForge.Cli.exe"
) | Set-Content -LiteralPath $sumsPath -Encoding ascii

$notesPath = Join-Path $releaseDir 'RELEASE_NOTES.md'
@"
# ElectroForge v$Version (Windows x64 Portable)

开箱即用的 Windows x64 便携发布包（无需安装、无需账号、默认离线运行）。

## 核心特性
- **2D 电路工作台（ngspice 47 / libngspice 进程内加速）**：原理图绘制、KiCad 9.0 符号库、ERC、DC/瞬态/AC 扫频/参数扫描/蒙特卡洛/逻辑分析仪、示波器/万用表/相量图实时联动、KiCad 9 / Multisim / SPICE 导出。
- **3D 机电沙盒（MuJoCo 4.1.0）**：原生倾斜静态斜坡（真实竖直重力）、多独立装配体独立电路网络与自定义控制通道、TB6612 / MOSFET / H 桥 / I²t 过流熔断器 / 3D 碰撞·限位·测距·光敏闭环传感器、PWM/PID/脚本状态机与步进电机控制层、带车体碰撞包络截断的 2 秒轨迹预测、仿真驱动迭代过障优化。
- **AI 原生、工程包与故障诊断**：内置 CLI + MCP 服务器、多候选方案实算验证（严格区分 ``verified_pass``/``verified_fail``/``unverified`` 与零母线电压拦截）、原子替换工程数据包导出（``.zip`` 防覆盖丢数据）、照片数字孪生与 20 组仿真合成样本故障诊断评测。

## 快速启动
1. 解压 ``$stageName.zip`` 到任意目录（支持中文路径）。
2. 双击 ``ElectroForge.exe`` 即可启动；按 **F1** 打开离线中文使用指南，按 **F5** 运行仿真。

## 校验码 (SHA-256)
- ``$stageName.zip``: ``$zipHash``
"@ | Set-Content -LiteralPath $notesPath -Encoding utf8

Write-Host "[4/4] 打包完成: $zipPath ($([Math]::Round((Get-Item $zipPath).Length / 1MB, 2)) MB)" -ForegroundColor Green
Write-Host "      校验文件: $sumsPath"
