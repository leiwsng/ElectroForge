[CmdletBinding()]
param([switch]$CheckOnly)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Push-Location -LiteralPath $root
try {
    & node scripts/agent/check-skills.mjs
    if ($LASTEXITCODE -ne 0) { throw 'Skill validation failed.' }
    $paths = @('AGENTS.md', 'GEMINI.md', 'skills', 'scripts/agent', 'docs/agents')
    $staged = @(git diff --cached --name-only)
    if ($LASTEXITCODE -ne 0) { throw 'Cannot inspect Git index.' }
    foreach ($path in $staged) {
        if ($path -notmatch '^(AGENTS\.md|GEMINI\.md|skills/|scripts/agent/|docs/agents/)') {
            throw "Unrelated staged file found: $path. Keep it separate before committing skills."
        }
    }
    git status --short -- @paths
    if ($LASTEXITCODE -ne 0) { throw 'Cannot inspect scoped status.' }
    if ($CheckOnly) { 'CheckOnly: no Git writes attempted.'; return }
    & git add -- @paths
    if ($LASTEXITCODE -ne 0) { throw 'Cannot stage skills. Run in a local terminal with write access to .git.' }
    & git diff --cached --check
    if ($LASTEXITCODE -ne 0) { throw 'Staged whitespace check failed.' }
    & git diff --cached --stat
    & git commit -m 'Add portable ElectroForge agent skills and validation workflows'
    if ($LASTEXITCODE -ne 0) { throw 'Commit failed. Files remain available; inspect local Git identity and permissions.' }
    'Local commit created. No push was attempted.'
} finally {
    Pop-Location
}
