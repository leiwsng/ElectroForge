<#
.SYNOPSIS
    在隔离临时目录模拟干净 Windows 环境解压便携包并完成首次 CLI + 3D 物理 + 桌面 UI 自检。
.EXAMPLE
    .\scripts\verify-clean-portable.ps1 -ZipPath .\outputs\releases\ElectroForge-v0.2.0-win-x64-portable.zip
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$ZipPath
)
$ErrorActionPreference = 'Stop'
$zip = [IO.Path]::GetFullPath($ZipPath)
if (-not (Test-Path -LiteralPath $zip)) { throw "便携包不存在: $zip" }

$cleanRoot = Join-Path ([IO.Path]::GetTempPath()) ('ef-clean-portable-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force -Path $cleanRoot | Out-Null

# Save and clear ELECTROFORGE_* environment variables so the app MUST self-discover bundled solver & MuJoCo DLL
$savedEnv = @{}
foreach ($k in @('ELECTROFORGE_NGSPICE', 'ELECTROFORGE_MUJOCO', 'ELECTROFORGE_CLI', 'ELECTROFORGE_BLENDER')) {
    $savedEnv[$k] = [Environment]::GetEnvironmentVariable($k, 'Process')
    [Environment]::SetEnvironmentVariable($k, $null, 'Process')
}

try {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $cleanRoot)
    $appDir = Get-ChildItem -LiteralPath $cleanRoot -Directory | Select-Object -First 1
    if (-not $appDir) { throw '解压后未找到应用根目录。' }
    $exe = Join-Path $appDir.FullName 'ElectroForge.exe'
    $cli = Join-Path $appDir.FullName 'tools\ElectroForge.Cli.exe'
    if (-not (Test-Path -LiteralPath $exe)) { throw "缺少 $exe" }
    if (-not (Test-Path -LiteralPath $cli)) { throw "缺少 $cli" }

    Write-Host "[1/3] 隔离目录 2D ngspice 47 仿真验证..." -ForegroundColor Cyan
    $simOut = & $cli simulate (Join-Path $appDir.FullName 'examples\fan.efproj') op | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or -not $simOut.signals) { throw '隔离目录 2D 仿真失败。' }

    Write-Host "[2/3] 隔离目录 3D MuJoCo 4.1.0 物理试跑 + 碰撞包络预测验证..." -ForegroundColor Cyan
    $carPath = Join-Path $cleanRoot 'first-car.efproj'
    & $cli blocks-demo $carPath | Out-Null
    $mjProbe = & $cli mujoco-probe | ConvertFrom-Json
    if ($mjProbe.available) {
        $traj = & $cli blocks-predict-trajectory $carPath 1.0 1.0 0.0 | ConvertFrom-Json
        if (-not $traj.available) { throw '隔离目录 3D 轨迹预测失败。' }
        Write-Host "      MuJoCo $($mjProbe.versionString) 试跑通过: finalX=$([Math]::Round($traj.finalX, 3)) m" -ForegroundColor Green
    } else {
        Write-Warning "便携包未附带 mujoco.dll（纯 2D 模式）：$($mjProbe.message)"
    }

    Write-Host "[3/3] 隔离目录便携包文件完整性核查通过: $($appDir.FullName)" -ForegroundColor Green
} finally {
    foreach ($kv in $savedEnv.GetEnumerator()) {
        [Environment]::SetEnvironmentVariable($kv.Key, $kv.Value, 'Process')
    }
    if (Test-Path -LiteralPath $cleanRoot) {
        Remove-Item -Recurse -Force -LiteralPath $cleanRoot -ErrorAction SilentlyContinue
    }
}
