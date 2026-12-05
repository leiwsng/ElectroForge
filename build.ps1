param(
    [Parameter(Mandatory = $true)]
    [string] $NgspiceRoot
)
$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { throw '需要 Windows x64 .NET Framework 4.x。' }
$solverRoot = (Resolve-Path -LiteralPath $NgspiceRoot).Path
$sourceSolver = Join-Path $solverRoot 'bin\ngspice_con.exe'
$sourceLicense = Join-Path $solverRoot 'docs\COPYING'
$sourceInit = Join-Path $solverRoot 'share\ngspice\scripts\spinit'
if (-not (Test-Path -LiteralPath $sourceSolver) -or -not (Test-Path -LiteralPath $sourceLicense) -or
    -not (Test-Path -LiteralPath $sourceInit)) {
    throw 'NgspiceRoot 需要指向官方 ngspice Windows 包内的 Spice64 目录。'
}
$stage = Join-Path $PSScriptRoot 'outputs\ElectroForge'
$tools = Join-Path $stage 'tools'
$solverDir = Join-Path $stage 'solver'
$bin = Join-Path $solverDir 'bin'
$initDir = Join-Path $solverDir 'share\ngspice\scripts'
$modules = Join-Path $solverDir 'lib\ngspice'
$work = Join-Path $PSScriptRoot 'work'
New-Item -ItemType Directory -Force -Path $stage, $tools, $work, $bin, $initDir, $modules | Out-Null

$coreSources = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src\Core') -Filter '*.cs' -File | Select-Object -ExpandProperty FullName)
$desktopSources = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src\Desktop') -Filter '*.cs' -File | Select-Object -ExpandProperty FullName)
$common = @('/nologo', '/platform:x64', '/codepage:65001', '/utf8output', '/optimize+', '/r:System.Runtime.Serialization.dll', '/r:System.Xml.dll')
function Invoke-Compiler([string[]] $CompilerArguments) {
    & $compiler @CompilerArguments
    if ($LASTEXITCODE -ne 0) { throw 'Windows 编译失败。' }
}
Invoke-Compiler ($common + @('/target:winexe', '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', "/out:$stage\ElectroForge.exe") + $coreSources + $desktopSources)
Invoke-Compiler ($common + @('/target:exe', "/out:$tools\ElectroForge.Cli.exe") + $coreSources + (Join-Path $PSScriptRoot 'src\Cli\Program.cs'))
Invoke-Compiler ($common + @('/target:exe', "/out:$work\Verify.exe") + $coreSources + (Join-Path $PSScriptRoot 'tests\Verify.cs'))

Copy-Item -LiteralPath $sourceSolver -Destination $bin
Get-ChildItem -LiteralPath (Join-Path $solverRoot 'bin') -Filter '*.dll' -File |
    Copy-Item -Destination $bin
Copy-Item -LiteralPath $sourceInit -Destination $initDir
Get-ChildItem -LiteralPath (Join-Path $solverRoot 'lib\ngspice') -Filter '*.cm' -File |
    Copy-Item -Destination $modules
Copy-Item -LiteralPath $sourceLicense -Destination $solverDir
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'THIRD_PARTY_NOTICES.md') -Destination $stage
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LICENSE') -Destination $stage
$validatedSolver = Join-Path $bin 'ngspice_con.exe'
$priorSolver = $env:ELECTROFORGE_NGSPICE
try {
    $env:ELECTROFORGE_NGSPICE = $validatedSolver
    & (Join-Path $work 'Verify.exe')
    if ($LASTEXITCODE -ne 0) { throw '数值验收失败。' }
}
finally {
    $env:ELECTROFORGE_NGSPICE = $priorSolver
}

Write-Output "Windows 程序 $(Join-Path $stage 'ElectroForge.exe')"
