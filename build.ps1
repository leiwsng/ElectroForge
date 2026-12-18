param(
    [Parameter(Mandatory = $true)]
    [string] $NgspiceRoot,
    [string] $OutputDirectory = (Join-Path $PSScriptRoot 'outputs\ElectroForge-v0.1')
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
$stage = [IO.Path]::GetFullPath($OutputDirectory)
$tools = Join-Path $stage 'tools'
$examples = Join-Path $stage 'examples'
$sdk = Join-Path $stage 'sdk'
$mcp = Join-Path $tools 'mcp'
$solverDir = Join-Path $stage 'solver'
$bin = Join-Path $solverDir 'bin'
$initDir = Join-Path $solverDir 'share\ngspice\scripts'
$modules = Join-Path $solverDir 'lib\ngspice'
$work = Join-Path $PSScriptRoot 'work\verify-v01'
New-Item -ItemType Directory -Force -Path $stage, $tools, $examples, $sdk, $mcp, $work, $bin, $initDir, $modules | Out-Null

$helixPackage = Join-Path $PSScriptRoot 'third_party\helixtoolkit.wpf.2.27.3.nupkg'
$helixHash = '7AA1EC52E860B2D4C2967924E570676CF8E29662B3A860A609E4B46711EB1D7F'
if ((Get-FileHash -LiteralPath $helixPackage -Algorithm SHA256).Hash -ne $helixHash) { throw 'Helix Toolkit 包校验失败。' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($helixPackage)
try {
    [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry('lib/net462/HelixToolkit.Wpf.dll'), (Join-Path $stage 'HelixToolkit.Wpf.dll'), $true)
    [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry('LICENSE'), (Join-Path $stage 'HelixToolkit-LICENSE.txt'), $true)
    [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry('AUTHORS'), (Join-Path $stage 'HelixToolkit-AUTHORS.txt'), $true)
}
finally { $archive.Dispose() }

$coreSources = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src\Core') -Filter '*.cs' -File | Select-Object -ExpandProperty FullName)
$desktopSources = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src\Desktop') -Filter '*.cs' -File | Select-Object -ExpandProperty FullName)
$common = @('/nologo', '/platform:x64', '/codepage:65001', '/utf8output', '/optimize+', '/r:System.Runtime.Serialization.dll', '/r:System.Xml.dll', '/r:System.IO.Compression.dll', '/r:System.IO.Compression.FileSystem.dll')
function Invoke-Compiler([string[]] $CompilerArguments) {
    & $compiler @CompilerArguments
    if ($LASTEXITCODE -ne 0) { throw 'Windows 编译失败。' }
}
$core = Join-Path $stage 'ElectroForge.Core.dll'
Invoke-Compiler ($common + @('/target:library', "/out:$core", "/resource:$PSScriptRoot\src\Core\blender.py,ElectroForge.blender.py") + $coreSources)
$wpfRoot = Join-Path (Split-Path -Parent $compiler) 'WPF'
$wpf = 'PresentationFramework.dll', 'PresentationCore.dll', 'WindowsBase.dll', 'WindowsFormsIntegration.dll' |
    ForEach-Object { '/r:' + (Join-Path $wpfRoot $_) }
$appIcon = Join-Path $PSScriptRoot 'src\Desktop\ElectroForge.ico'
Invoke-Compiler ($common + @('/target:winexe', '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:System.Xaml.dll',
    "/win32manifest:$(Join-Path $PSScriptRoot 'src\Desktop\ElectroForge.manifest')",
    "/win32icon:$appIcon", "/resource:$appIcon,ElectroForge.ico",
    "/r:$core", "/r:$stage\HelixToolkit.Wpf.dll", "/out:$stage\ElectroForge.exe") + $wpf + $desktopSources)
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'src\Desktop\ElectroForge.exe.config') -Destination $stage
Invoke-Compiler ($common + @('/target:exe', '/r:System.Drawing.dll', "/r:$core", "/out:$tools\ElectroForge.Cli.exe") + (Join-Path $PSScriptRoot 'src\Cli\Program.cs') + (Join-Path $PSScriptRoot 'src\Desktop\GbSchematicExport.cs'))
Invoke-Compiler ($common + @('/target:exe', "/r:$core", "/out:$work\Verify.exe") + (Join-Path $PSScriptRoot 'tests\Verify.cs'))
Invoke-Compiler ($common + @('/target:library', "/r:$core", "/out:$examples\ElectroForge.Workshop.dll") + (Join-Path $PSScriptRoot 'examples\workshop\Workshop.cs'))
Copy-Item -LiteralPath $core -Destination $tools
Copy-Item -LiteralPath $core -Destination $sdk
Copy-Item -LiteralPath $core -Destination $work
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'examples\workshop\Workshop.cs') -Destination $sdk
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'examples\host\Simulate.cs') -Destination $sdk
Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'examples') -File | Copy-Item -Destination $examples
$courseExamples = Join-Path $PSScriptRoot 'examples\courses'
if (Test-Path -LiteralPath $courseExamples) {
    Copy-Item -LiteralPath $courseExamples -Destination $examples -Recurse -Force
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'mcp\server.mjs'),(Join-Path $PSScriptRoot 'mcp\package.json'),
    (Join-Path $PSScriptRoot 'mcp\package-lock.json') -Destination $mcp

Copy-Item -LiteralPath $sourceSolver -Destination $bin
Get-ChildItem -LiteralPath (Join-Path $solverRoot 'bin') -Filter '*.dll' -File |
    Copy-Item -Destination $bin
$dllCandidate = Join-Path $PSScriptRoot 'third_party\ngspice-dll\Spice64_dll\dll-vs\ngspice.dll'
if (Test-Path -LiteralPath $dllCandidate) {
    Copy-Item -LiteralPath $dllCandidate -Destination $bin -Force
}
Copy-Item -LiteralPath $sourceInit -Destination $initDir
Get-ChildItem -LiteralPath (Join-Path $solverRoot 'lib\ngspice') -Filter '*.cm' -File |
    Copy-Item -Destination $modules
Copy-Item -LiteralPath $sourceLicense -Destination $solverDir
Copy-Item -LiteralPath (Join-Path $solverRoot 'docs\AUTHORS') -Destination $solverDir
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'THIRD_PARTY_NOTICES.md') -Destination $stage
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LICENSE') -Destination $stage
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.md') -Destination $stage
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'ROADMAP.md') -Destination $stage
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'docs') -Destination $stage -Recurse -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'third_party\licenses') -Destination $stage -Recurse -Force
$symbolLibrary = Join-Path $PSScriptRoot 'third_party\kicad-symbols-9.0.0'
Copy-Item -LiteralPath $symbolLibrary -Destination $stage -Recurse -Force
$validatedSolver = Join-Path $bin 'ngspice_con.exe'
$priorSolver = $env:ELECTROFORGE_NGSPICE
try {
    $env:ELECTROFORGE_NGSPICE = $validatedSolver
    & (Join-Path $work 'Verify.exe') $examples
    if ($LASTEXITCODE -ne 0) { throw '数值验收失败。' }
}
finally {
    $env:ELECTROFORGE_NGSPICE = $priorSolver
}

Write-Output "Windows 程序 $(Join-Path $stage 'ElectroForge.exe')"
