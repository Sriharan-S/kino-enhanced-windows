<#
.SYNOPSIS
  Downloads the pinned yt-dlp and QuickJS-ng builds for one architecture (or all) into libs\ytdlp\<arch> (not committed).

.DESCRIPTION
  Native YouTube (0.7.0) runs yt-dlp, which needs a JavaScript runtime for YouTube's challenges; Kino ships QuickJS-ng.
  Both come from their projects' GitHub releases, each file checked against a pinned SHA-256 (yt-dlp's are the ones in its
  release's SHA2-256SUMS; QuickJS-ng publishes none, so its were taken from the downloaded release files).
    x64    yt-dlp.exe        + qjs-windows-x86_64.exe
    x86    yt-dlp_x86.exe    + qjs-windows-x86.exe
    arm64  yt-dlp_arm64.exe  + qjs-windows-x86.exe (QuickJS-ng has no ARM64 Windows build; Windows on ARM runs x86 programs)
  Each lands as yt-dlp.exe and qjs.exe, with version.txt (the yt-dlp version, which Kino's updater compares); the
  third-party notices come from third-party\ (Kino.App.csproj). Where github.com's download pages are blocked (some company proxies), the same files are fetched
  through GitHub's API; the checksums decide either way.

.EXAMPLE
  .\tools\Fetch-YtDlp.ps1              # x64
  .\tools\Fetch-YtDlp.ps1 -Arch arm64
  .\tools\Fetch-YtDlp.ps1 -All
#>
[CmdletBinding()]
param(
    [ValidateSet('x64', 'x86', 'arm64')][string]$Arch = 'x64',
    [switch]$All,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$ytDlpVersion = '2026.12.12'
$quickJsVersion = 'v0.18.0'
$files = @{
    'yt-dlp.exe'             = @{ Repo = 'yt-dlp/yt-dlp'; Tag = $ytDlpVersion; Sha256 = '4ecf269cf8d492df9a1e5c8b52658a2b531bb18cb7739045229707fa3d8c76b6' }
    'yt-dlp_x86.exe'         = @{ Repo = 'yt-dlp/yt-dlp'; Tag = $ytDlpVersion; Sha256 = '297e4b4e86a1b7fe35c154b1391e99bca7e3025b7dd96afa9fca794389acc863' }
    'yt-dlp_arm64.exe'       = @{ Repo = 'yt-dlp/yt-dlp'; Tag = $ytDlpVersion; Sha256 = '3d672ebda85418e572033f6239c9f93f1c93b0db4f85460a84e62333e3e2a229' }
    'qjs-windows-x86_64.exe' = @{ Repo = 'quickjs-ng/quickjs'; Tag = $quickJsVersion; Sha256 = 'ff03398d74ea6e6bd3a8e58058f7003225abcac229d7d57775b7aaae812a49c7' }
    'qjs-windows-x86.exe'    = @{ Repo = 'quickjs-ng/quickjs'; Tag = $quickJsVersion; Sha256 = '79aa85a8208596dc04333e99726c254d43b9e814803f2100ea593341f2c95b0e' }
}
$perArch = @{
    x64   = @{ YtDlp = 'yt-dlp.exe'; Qjs = 'qjs-windows-x86_64.exe' }
    x86   = @{ YtDlp = 'yt-dlp_x86.exe'; Qjs = 'qjs-windows-x86.exe' }
    arm64 = @{ YtDlp = 'yt-dlp_arm64.exe'; Qjs = 'qjs-windows-x86.exe' }
}
$root = Split-Path -Parent $PSScriptRoot
$cache = Join-Path $root 'libs\ytdlp\_downloads'
New-Item -ItemType Directory -Force $cache | Out-Null

function Test-Pin([string]$path, [string]$sha) {
    (Test-Path $path) -and (Get-FileHash $path -Algorithm SHA256).Hash.ToLowerInvariant() -eq $sha
}

# One release file, checked against its pin: from github.com, else through the API (the same file).
function Get-Pinned([string]$name) {
    $pin = $files[$name]
    $out = Join-Path $cache $name
    if (Test-Pin $out $pin.Sha256) { return $out }
    $url = "https://github.com/$($pin.Repo)/releases/download/$($pin.Tag)/$name"
    Write-Host "Downloading $name ($($pin.Tag)) ..."
    try { Invoke-WebRequest -Uri $url -OutFile $out -UseBasicParsing } catch { Write-Host "  $url failed: $($_.Exception.Message)" }
    if (-not (Test-Pin $out $pin.Sha256)) {
        Write-Host "  not the pinned file; trying GitHub's API"
        $release = Invoke-RestMethod -Uri "https://api.github.com/repos/$($pin.Repo)/releases/tags/$($pin.Tag)" -UseBasicParsing
        $asset = $release.assets | Where-Object { $_.name -eq $name } | Select-Object -First 1
        if (-not $asset) { throw "$name isn't in $($pin.Repo) $($pin.Tag)" }
        Invoke-WebRequest -Uri $asset.url -OutFile $out -Headers @{ Accept = 'application/octet-stream' } -UseBasicParsing
    }
    if (-not (Test-Pin $out $pin.Sha256)) {
        $actual = (Get-FileHash $out -Algorithm SHA256).Hash.ToLowerInvariant()
        Remove-Item $out -Force
        throw "SHA-256 mismatch for $name`: expected $($pin.Sha256), got $actual"
    }
    $out
}

foreach ($a in $(if ($All) { 'x64', 'x86', 'arm64' } else { $Arch })) {
    $target = Join-Path $root "libs\ytdlp\$a"
    $want = $perArch[$a]
    $ytDlp = Join-Path $target 'yt-dlp.exe'
    $qjs = Join-Path $target 'qjs.exe'
    if (-not $Force -and (Test-Pin $ytDlp $files[$want.YtDlp].Sha256) -and (Test-Pin $qjs $files[$want.Qjs].Sha256) -and (Test-Path (Join-Path $target 'version.txt'))) {
        Write-Host "yt-dlp and QuickJS-ng ($a) already present in $target (use -Force to download again)."
        continue
    }
    New-Item -ItemType Directory -Force $target | Out-Null
    Copy-Item (Get-Pinned $want.YtDlp) $ytDlp -Force
    Copy-Item (Get-Pinned $want.Qjs) $qjs -Force
    [IO.File]::WriteAllText((Join-Path $target 'version.txt'), $ytDlpVersion)
    Write-Host "yt-dlp $ytDlpVersion and QuickJS-ng $quickJsVersion ($a) ready in $target"
}
