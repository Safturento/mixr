# Builds the setup program and its update manifest. The workflow and a person run it the same way.
#
#   scripts/build-installer.ps1 -Version 0.1.42
#
# Writes <OutputDir>\mixr-setup.exe and <OutputDir>\update.json ({"version":"0.1.42","sha256":"<hex>"}).
# Needs the .NET 10 SDK and Inno Setup 6.7. Set ISCC to the path of ISCC.exe when it is somewhere else.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Version,
    [string]$OutputDir = (Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts\installer')
)

$ErrorActionPreference = 'Stop'

function Fail([string]$What) {
    Write-Host "build-installer FAILED: $What" -ForegroundColor Red
    exit 1
}

function Run([string]$What, [string]$Program, [string[]]$Arguments) {
    Write-Host "> $What"
    & $Program @Arguments
    if ($LASTEXITCODE -ne 0) { Fail "$What exited with code $LASTEXITCODE" }
}

if ($Version -notmatch '^\d+\.\d+\.\d+$') { Fail "-Version must look like 0.1.42, not '$Version'." }

$root = Split-Path $PSScriptRoot -Parent
$publish = Join-Path $root 'artifacts\publish'
$OutputDir = [System.IO.Path]::GetFullPath($OutputDir)

$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if (-not $dotnet) { Fail 'dotnet is not on PATH. Install the .NET 10 SDK.' }

$iscc = $env:ISCC
if (-not $iscc) {
    $candidates = @(
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
    )
    $iscc = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $iscc -or -not (Test-Path $iscc)) { Fail 'ISCC.exe not found. Install Inno Setup 6.7 or set the ISCC variable to its path.' }

if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
New-Item -ItemType Directory -Force $OutputDir | Out-Null
Remove-Item (Join-Path $OutputDir 'mixr-setup.exe'), (Join-Path $OutputDir 'update.json') -ErrorAction SilentlyContinue

Run 'dotnet publish' $dotnet.Source @(
    'publish', (Join-Path $root 'src\Mixr.App'), '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
    "-p:Version=$Version", '-p:DebugType=none', '-p:DebugSymbols=false', '--nologo', '-v', 'quiet', '-o', $publish)
if (-not (Test-Path (Join-Path $publish 'mixr.exe'))) { Fail "dotnet publish did not produce $publish\mixr.exe." }

$fileCount = @(Get-ChildItem $publish -Recurse -File).Count
Run 'ISCC' $iscc @(
    "/DAppVersion=$Version", "/DPublishDir=$publish", "/DFileCount=$fileCount", "/O$OutputDir", '/Fmixr-setup', '/Qp', (Join-Path $root 'installer\mixr.iss'))

$setup = Join-Path $OutputDir 'mixr-setup.exe'
if (-not (Test-Path $setup)) { Fail "ISCC did not produce $setup." }

$sha256 = (Get-FileHash -Algorithm SHA256 $setup).Hash.ToLowerInvariant()
$manifest = '{{"version":"{0}","sha256":"{1}"}}' -f $Version, $sha256
[System.IO.File]::WriteAllText((Join-Path $OutputDir 'update.json'), $manifest, (New-Object System.Text.UTF8Encoding $false))

Write-Host "Built $setup ($([math]::Round((Get-Item $setup).Length / 1MB, 1)) MB), version $Version, sha256 $sha256"
