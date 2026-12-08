[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$compiler = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$solver = Join-Path $root 'outputs\ElectroForge-v0.1\solver\bin\ngspice_con.exe'
[ordered]@{
    project = $root
    compiler = Test-Path -LiteralPath $compiler
    node = [bool](Get-Command node -ErrorAction SilentlyContinue)
    pythonLauncher = [bool](Get-Command py -ErrorAction SilentlyContinue)
    solverAtDefaultPath = Test-Path -LiteralPath $solver
    helixPackage = Test-Path -LiteralPath (Join-Path $root 'third_party\helixtoolkit.wpf.2.27.3.nupkg')
    mcpDependencies = Test-Path -LiteralPath (Join-Path $root 'mcp\node_modules\@modelcontextprotocol\sdk\package.json')
    codexCliPathConfigured = [bool]$env:CODEX_CLI_PATH
    desktopControl = 'NOT-PROBED: use host native desktop tool; configuration alone does not prove availability'
} | ConvertTo-Json
