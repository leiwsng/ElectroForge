[CmdletBinding()]
param(
    [ValidateSet('Build','Mcp','Mock','All')]
    [string]$Layer = 'Build',
    [string]$NgspiceRoot,
    [string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $root 'outputs\agent-skills-check' }
$stage = [IO.Path]::GetFullPath($OutputDirectory)
$allowed = [IO.Path]::GetFullPath((Join-Path $root 'outputs')) + [IO.Path]::DirectorySeparatorChar
if (-not $stage.StartsWith($allowed, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'OutputDirectory must be a child of project outputs/.'
}
$logDir = Join-Path $root 'work\agent-skills'
New-Item -ItemType Directory -Force -Path $logDir | Out-Null
$runId = [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff') + '-' + [Guid]::NewGuid().ToString('N').Substring(0,8)
$log = Join-Path $logDir ($runId + '-' + $Layer + '.log')
$oldCli = $env:ELECTROFORGE_CLI
$oldSolver = $env:ELECTROFORGE_NGSPICE
$oldLocation = Get-Location
function Invoke-Checked([string]$Label, [scriptblock]$Action) {
    "START $Label $([DateTime]::UtcNow.ToString('o'))" | Tee-Object -FilePath $log -Append
    & $Action 2>&1 | Tee-Object -FilePath $log -Append
    $code = $LASTEXITCODE
    if ($code -ne 0) { throw "$Label failed with exit $code; see $log" }
    "PASS $Label exit=0" | Tee-Object -FilePath $log -Append
}
function Get-SourceFingerprint {
    $paths = @(
        Get-ChildItem -LiteralPath (Join-Path $root 'src'), (Join-Path $root 'tests'), (Join-Path $root 'mcp'), (Join-Path $root 'examples') -File -Recurse |
            Where-Object { $_.FullName -notmatch '[\\/]node_modules[\\/]' }
        Get-Item -LiteralPath (Join-Path $root 'build.ps1')
    ) | Sort-Object FullName
    return (($paths | ForEach-Object {
        $_.FullName.Substring($root.Length + 1) + ' ' + (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
    }) -join "`n")
}
try {
    Set-Location -LiteralPath $root
    if ($Layer -in 'Build','All') {
        if (-not $NgspiceRoot) {
            throw 'Provide -NgspiceRoot pointing to a full official Spice64 directory (including docs/COPYING).'
        }
        # Existing build.ps1 also writes work/verify-v01: do not run concurrent builds.
        Invoke-Checked 'build.ps1 + real ngspice numerical suite' {
            & (Join-Path $root 'build.ps1') -NgspiceRoot $NgspiceRoot -OutputDirectory $stage
        }
        Get-SourceFingerprint | Set-Content -LiteralPath (Join-Path $stage 'agent-build-source.txt') -Encoding utf8
        Get-FileHash -LiteralPath (Join-Path $root 'work\verify-v01\Verify.exe') -Algorithm SHA256 |
            Select-Object -ExpandProperty Hash | Set-Content -LiteralPath (Join-Path $stage 'agent-verify-hash.txt')
        git -C $root rev-parse HEAD | Set-Content -LiteralPath (Join-Path $stage 'agent-build-head.txt')
        if ($LASTEXITCODE -ne 0) { throw 'Cannot record build HEAD.' }
        git -C $root diff --binary -- src tests mcp build.ps1 |
            Set-Content -LiteralPath (Join-Path $stage 'agent-build-working-diff.txt')
        if ($LASTEXITCODE -ne 0) { throw 'Cannot record working diff.' }
    }
    $env:ELECTROFORGE_CLI = Join-Path $stage 'tools\ElectroForge.Cli.exe'
    $env:ELECTROFORGE_NGSPICE = Join-Path $stage 'solver\bin\ngspice_con.exe'
    if ($Layer -in 'Mcp','Mock','All') {
        $fingerprintPath = Join-Path $stage 'agent-build-source.txt'
        if (-not (Test-Path -LiteralPath $fingerprintPath) -or
            (Get-Content -Raw -LiteralPath $fingerprintPath).TrimEnd() -cne (Get-SourceFingerprint)) {
            throw 'Sources changed or fingerprint missing. Run Build again before regression.'
        }
        foreach ($required in @($env:ELECTROFORGE_CLI, $env:ELECTROFORGE_NGSPICE,
            (Join-Path $stage 'agent-build-head.txt'))) {
            if (-not (Test-Path -LiteralPath $required)) { throw "Run Build first; missing $required" }
        }
    }
    if ($Layer -in 'Mcp','All') {
        if (-not (Test-Path -LiteralPath (Join-Path $root 'mcp\node_modules\@modelcontextprotocol\sdk\package.json'))) {
            throw 'MCP dependencies missing. Review mcp/package-lock.json before running npm.cmd --prefix mcp ci.'
        }
        Invoke-Checked 'MCP regression' { & node (Join-Path $root 'mcp\verify.mjs') }
    }
    if ($Layer -in 'Mock','All') {
        $verifyHashPath = Join-Path $stage 'agent-verify-hash.txt'
        $verifyExe = Join-Path $root 'work\verify-v01\Verify.exe'
        if (-not (Test-Path -LiteralPath $verifyHashPath) -or
            -not (Test-Path -LiteralPath $verifyExe) -or
            (Get-Content -Raw -LiteralPath $verifyHashPath).Trim() -ne (Get-FileHash -LiteralPath $verifyExe -Algorithm SHA256).Hash) {
            throw 'Shared Verify.exe changed or missing. Run Build again.'
        }
        Invoke-Checked 'loopback model + real solver' {
            & node (Join-Path $root 'tests\mock-model.mjs') $env:ELECTROFORGE_NGSPICE
        }
    }
    "PASS selected layers: $Layer. Desktop UI: NOT-RUN. Log: $log"
} catch {
    "FAIL/BLOCKED: $($_.Exception.Message)" | Add-Content -LiteralPath $log
    throw
} finally {
    $env:ELECTROFORGE_CLI = $oldCli
    $env:ELECTROFORGE_NGSPICE = $oldSolver
    Set-Location -LiteralPath $oldLocation
}
