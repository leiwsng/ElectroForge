<#
.SYNOPSIS
    一键拉取并 SHA-256 校验 ElectroForge 运行与构建所需的外部原生依赖：
    - ngspice 47 (Windows x64) -> third_party\ngspice\Spice64
    - MuJoCo 4.1.0 (Windows x64 mujoco.dll) -> third_party\mujoco\bin\mujoco.dll
.EXAMPLE
    .\scripts\setup-deps.ps1
    .\scripts\setup-deps.ps1 -SkipMuJoCo
    .\scripts\setup-deps.ps1 -LocalNgspiceArchive C:\Downloads\ngspice-47_64.7z -LocalMuJoCoArchive C:\Downloads\mujoco-4.1.0-windows-x86_64.zip
#>
[CmdletBinding()]
param(
    [switch]$SkipNgspice,
    [switch]$SkipMuJoCo,
    [string]$LocalNgspiceArchive = '',
    [string]$LocalMuJoCoArchive = ''
)
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$root = Split-Path -Parent $PSScriptRoot
$cacheDir = Join-Path $root 'work\deps-cache'
New-Item -ItemType Directory -Force -Path $cacheDir | Out-Null

# Pinned official release metadata & verified SHA-256 checksums
$ngspiceUrl = 'https://sourceforge.net/projects/ngspice/files/ng-spice-rework/47/ngspice-47_64.7z/download'
$ngspiceSha256 = '59225971BD68CDD1199443649AA4615A9E6D684933F205AB49006A3942518F5A'
$ngspiceDest = Join-Path $root 'third_party\ngspice\Spice64'

$ngspiceDllUrl = 'https://sourceforge.net/projects/ngspice/files/ng-spice-rework/47/ngspice-47_dll_64.7z/download'
$ngspiceDllSha256 = '5BF5EEC7DB989F74849CDB32F7DF62693F4F149CCEEEBCBD222EB35C2BB821EB'
$ngspiceDllDest = Join-Path $root 'third_party\ngspice-dll\Spice64_dll\dll-vs\ngspice.dll'

$mujocoUrl = 'https://github.com/google-deepmind/mujoco/releases/download/4.1.0/mujoco-4.1.0-windows-x86_64.zip'
$mujocoDllSha256 = 'C1F15F74C7841926B06325033E6E0E7212B4C2DA369150D7F32484970F5DA41A'
$mujocoDestDir = Join-Path $root 'third_party\mujoco\bin'
$mujocoDllDest = Join-Path $mujocoDestDir 'mujoco.dll'

function Assert-Sha256([string]$FilePath, [string]$ExpectedHash, [string]$Label) {
    $actual = (Get-FileHash -LiteralPath $FilePath -Algorithm SHA256).Hash.ToUpperInvariant()
    if ($actual -ne $ExpectedHash.ToUpperInvariant()) {
        throw "$Label SHA-256 校验失败！`n  期望: $ExpectedHash`n  实际: $actual"
    }
    Write-Host "[OK] $Label SHA-256 校验通过 ($actual)" -ForegroundColor Green
}

function Download-VerifiedFile([string]$Url, [string]$OutFile, [string]$UserAgent = 'Wget/1.21.4') {
    $curl = Get-Command curl.exe -ErrorAction SilentlyContinue
    if ($curl) {
        & $curl.Source -fsSL --retry 3 --retry-delay 2 -A $UserAgent -o $OutFile $Url
        if ($LASTEXITCODE -eq 0 -and (Test-Path -LiteralPath $OutFile) -and (Get-Item -LiteralPath $OutFile).Length -gt 0) {
            return
        }
        Remove-Item -Force -LiteralPath $OutFile -ErrorAction SilentlyContinue
    }
    Invoke-WebRequest -Uri $Url -OutFile $OutFile -UserAgent $UserAgent -UseBasicParsing
}

if (-not $SkipNgspice) {
    $existingExe = Join-Path $ngspiceDest 'bin\ngspice_con.exe'
    $existingCopy = Join-Path $ngspiceDest 'docs\COPYING'
    if ((Test-Path -LiteralPath $existingExe) -and (Test-Path -LiteralPath $existingCopy)) {
        Write-Host "[SKIP] ngspice 47 已就绪: $ngspiceDest" -ForegroundColor Cyan
    } else {
        $archive = if ($LocalNgspiceArchive) { $LocalNgspiceArchive } else { Join-Path $cacheDir 'ngspice-47_64.7z' }
        if (-not (Test-Path -LiteralPath $archive)) {
            Write-Host "[DL] 正在下载官方 ngspice 47 Windows x64..."
            Download-VerifiedFile $ngspiceUrl $archive 'Wget/1.21.4'
        }
        Assert-Sha256 $archive $ngspiceSha256 'ngspice-47_64.7z'

        $sevenZip = Get-Command 7z -ErrorAction SilentlyContinue
        if (-not $sevenZip) {
            $cand = @('C:\Program Files\7-Zip\7z.exe', 'C:\Program Files (x86)\7-Zip\7z.exe') | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
            if ($cand) { $sevenZip = @{ Source = $cand } }
        }
        $extractRoot = Join-Path $root 'third_party\ngspice'
        New-Item -ItemType Directory -Force -Path $extractRoot | Out-Null
        if ($sevenZip) {
            & $sevenZip.Source x $archive "-o$extractRoot" -y | Out-Null
            if ($LASTEXITCODE -ne 0) { throw '7z 解压 ngspice-47_64.7z 失败。' }
        } else {
            # Fallback: try tar.exe on Windows 11 (libarchive supports .7z)
            & tar -xf $archive -C $extractRoot
            if ($LASTEXITCODE -ne 0) {
                throw "无法解压 .7z（未检测到 7-Zip 且 tar 解压失败）。请安装 7-Zip 或手动将 $archive 解压到 $extractRoot。"
            }
        }
        if (-not (Test-Path -LiteralPath $existingExe)) {
            throw "解压后未找到 $existingExe，请检查目录结构。"
        }
        Write-Host "[OK] ngspice 47 已安装到 $ngspiceDest" -ForegroundColor Green
    }

    if (Test-Path -LiteralPath $ngspiceDllDest) {
        Write-Host "[SKIP] libngspice (ngspice.dll) 已就绪: $ngspiceDllDest" -ForegroundColor Cyan
    } else {
        $dllArchive = Join-Path $cacheDir 'ngspice-47_dll_64.7z'
        if (-not (Test-Path -LiteralPath $dllArchive)) {
            Write-Host "[DL] 正在下载官方 ngspice 47 Shared DLL (libngspice)..."
            Download-VerifiedFile $ngspiceDllUrl $dllArchive 'Wget/1.21.4'
        }
        Assert-Sha256 $dllArchive $ngspiceDllSha256 'ngspice-47_dll_64.7z'
        $dllExtractRoot = Join-Path $root 'third_party\ngspice-dll'
        New-Item -ItemType Directory -Force -Path $dllExtractRoot | Out-Null
        $sevenZip = Get-Command 7z -ErrorAction SilentlyContinue
        if (-not $sevenZip) {
            $cand = @('C:\Program Files\7-Zip\7z.exe', 'C:\Program Files (x86)\7-Zip\7z.exe') | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
            if ($cand) { $sevenZip = @{ Source = $cand } }
        }
        if ($sevenZip) {
            & $sevenZip.Source x $dllArchive "-o$dllExtractRoot" -y | Out-Null
            if ($LASTEXITCODE -ne 0) { throw '7z 解压 ngspice-47_dll_64.7z 失败。' }
        } else {
            & tar -xf $dllArchive -C $dllExtractRoot
            if ($LASTEXITCODE -ne 0) { throw 'tar 解压 ngspice-47_dll_64.7z 失败。' }
        }
        if (-not (Test-Path -LiteralPath $ngspiceDllDest)) {
            throw "解压后未找到 $ngspiceDllDest。"
        }
        Write-Host "[OK] libngspice (ngspice.dll) 已安装到 $ngspiceDllDest" -ForegroundColor Green
    }
}

if (-not $SkipMuJoCo) {
    if (Test-Path -LiteralPath $mujocoDllDest) {
        Assert-Sha256 $mujocoDllDest $mujocoDllSha256 'third_party\mujoco\bin\mujoco.dll'
    } else {
        $archive = if ($LocalMuJoCoArchive) { $LocalMuJoCoArchive } else { Join-Path $cacheDir 'mujoco-4.1.0-windows-x86_64.zip' }
        if (-not (Test-Path -LiteralPath $archive)) {
            Write-Host "[DL] 正在下载官方 MuJoCo 4.1.0 Windows x64..."
            Download-VerifiedFile $mujocoUrl $archive 'ElectroForge-Setup/1.0'
        }
        $tmpMj = Join-Path $cacheDir 'mujoco-extract'
        if (Test-Path -LiteralPath $tmpMj) { Remove-Item -Recurse -Force -LiteralPath $tmpMj }
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [IO.Compression.ZipFile]::ExtractToDirectory($archive, $tmpMj)
        $foundDll = Get-ChildItem -LiteralPath $tmpMj -Recurse -Filter 'mujoco.dll' -File | Select-Object -First 1
        if (-not $foundDll) { throw '压缩包内未找到 mujoco.dll。' }
        New-Item -ItemType Directory -Force -Path $mujocoDestDir | Out-Null
        Copy-Item -LiteralPath $foundDll.FullName -Destination $mujocoDllDest -Force
        $foundLic = Get-ChildItem -LiteralPath $tmpMj -Recurse -Filter 'LICENSE' -File | Select-Object -First 1
        if ($foundLic) { Copy-Item -LiteralPath $foundLic.FullName -Destination (Join-Path $root 'third_party\mujoco\LICENSE') -Force }
        Assert-Sha256 $mujocoDllDest $mujocoDllSha256 'third_party\mujoco\bin\mujoco.dll'
        Remove-Item -Recurse -Force -LiteralPath $tmpMj
    }
}

Write-Host "`n依赖就绪！下一步可执行构建：" -ForegroundColor Green
Write-Host "  .\build.ps1 -NgspiceRoot '$ngspiceDest'"
