[CmdletBinding()]
param(
    [string]$CliPath = '',
    [string]$KiCadCli = 'kicad-cli'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($CliPath)) {
    $CliPath = Join-Path $root 'outputs\agent-skills-check\tools\ElectroForge.Cli.exe'
}
$cli = [IO.Path]::GetFullPath($CliPath)
if (-not (Test-Path -LiteralPath $cli)) { throw "CLI not found: $cli. Run build first." }

$kicadCmd = Get-Command $KiCadCli -ErrorAction SilentlyContinue
$outDir = Join-Path $root 'work\kicad9-erc-check'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

$samples = @('divider', 'rc', 'rl', 'rectifier')
$results = @()
foreach ($s in $samples) {
    $ef = Join-Path $outDir "$s.efproj"
    $sch = Join-Path $outDir "$s.kicad_sch"
    $erc = Join-Path $outDir "$s-erc.json"
    & $cli sample $s $ef | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Failed generating sample $s" }
    & $cli export-kicad $ef $sch | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Failed exporting KiCad schematic for $s" }

    if ($kicadCmd) {
        & $kicadCmd.Source sch erc --format json --severity-all --exit-code-violations -o $erc $sch
        $code = $LASTEXITCODE
        $results += [pscustomobject]@{ Sample = $s; File = $sch; KiCad9Cli = 'EXECUTED'; ExitCode = $code; Report = $erc }
    } else {
        $results += [pscustomobject]@{ Sample = $s; File = $sch; KiCad9Cli = 'BLOCKED (kicad-cli not installed)'; ExitCode = -1; Report = '' }
    }
}

$results | Format-Table -AutoSize
if (-not $kicadCmd) {
    Write-Warning 'KiCad 9 (kicad-cli) is not installed on this host. Exported .kicad_sch files are saved in work\kicad9-erc-check for opening in KiCad 9.'
}
