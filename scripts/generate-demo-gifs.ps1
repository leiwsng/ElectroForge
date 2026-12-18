<#
.SYNOPSIS
    Records genuine, live desktop UI animated GIFs directly from the running ElectroForge.exe
    WinForms + HelixToolkit.Wpf 3D + ScopePanel windows via `ElectroForge.exe --record-demos`.
.EXAMPLE
    .\scripts\generate-demo-gifs.ps1
#>
[CmdletBinding()]
param(
    [string]$AppExe = '',
    [string]$OutputDir = ''
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($AppExe)) {
    $AppExe = Join-Path $root 'outputs\ElectroForge-v0.1\ElectroForge.exe'
}
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $root 'docs\assets'
}
if (-not (Test-Path -LiteralPath $AppExe)) {
    throw "未找到 $AppExe，请先运行 build.ps1。"
}
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

$env:ELECTROFORGE_NGSPICE = Join-Path (Split-Path -Parent $AppExe) 'solver\bin\ngspice_con.exe'
$proc = Start-Process -FilePath $AppExe -ArgumentList @('--record-demos', $OutputDir) -Wait -PassThru
if ($proc.ExitCode -ne 0) {
    $errLog = Join-Path $OutputDir 'record-demos-error.log'
    if (Test-Path -LiteralPath $errLog) { Get-Content -LiteralPath $errLog }
    throw "ElectroForge.exe --record-demos 执行失败（exit=$($proc.ExitCode)）。"
}
Get-ChildItem -LiteralPath $OutputDir -Filter 'demo-*.gif' | Select-Object Name, LastWriteTime, @{N='KB';E={[Math]::Round($_.Length/1024,1)}}
