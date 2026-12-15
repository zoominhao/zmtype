[CmdletBinding()]
param(
    [switch]$SkipTests,
    [switch]$SkipInstall,
    [switch]$SelfContained,
    [switch]$OpenSettings,
    [switch]$OpenApps
)

$ErrorActionPreference = 'Stop'

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$ProjectDir = Split-Path -Parent $ScriptDir
$WinDir = Join-Path $ProjectDir 'windows'
$TestsProj = Join-Path $WinDir 'ZMType.Tests\ZMType.Tests.csproj'
$AppProj = Join-Path $WinDir 'ZMType.App\ZMType.App.csproj'
$DistDir = Join-Path $ProjectDir 'dist'
$DistExe = Join-Path $DistDir 'ZMType.exe'
$InstallDir = Join-Path $env:LOCALAPPDATA 'Programs\ZMType'
$InstallExe = Join-Path $InstallDir 'ZMType.exe'

if (-not $SkipTests) {
    Write-Host 'Running ZMType.Tests...'
    dotnet test $TestsProj -c Release
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

Write-Host 'Publishing single-file ZMType.exe (Release, win-x64)...'
if (Test-Path $DistDir) {
    Remove-Item (Join-Path $DistDir 'ZMType.*') -Force -ErrorAction SilentlyContinue
}
New-Item -ItemType Directory -Force -Path $DistDir | Out-Null

$scFlag = if ($SelfContained) { 'true' } else { 'false' }
$publishArgs = @(
    'publish', $AppProj,
    '-c', 'Release',
    '-r', 'win-x64',
    '--self-contained', $scFlag,
    '-p:PublishSingleFile=true',
    '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:DebugType=none',
    '-p:DebugSymbols=false',
    '-o', $DistDir
)
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

if (-not (Test-Path $DistExe)) {
    throw "Error: published binary not found at $DistExe"
}

$sizeMb = [Math]::Round((Get-Item $DistExe).Length / 1MB, 2)
Write-Host "Built single-file binary: $DistExe ($sizeMb MB)"

if (-not $SkipInstall) {
    Write-Host 'Stopping running ZMType instance (if any)...'
    Get-Process -Name 'ZMType' -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 350

    Write-Host "Installing to $InstallExe..."
    New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
    Copy-Item $DistExe $InstallExe -Force

    # Create Start Menu shortcut
    $startMenuDir = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs'
    if (Test-Path $startMenuDir) {
        $lnkPath = Join-Path $startMenuDir 'ZMType.lnk'
        $shell = New-Object -ComObject WScript.Shell
        $shortcut = $shell.CreateShortcut($lnkPath)
        $shortcut.TargetPath = $InstallExe
        $shortcut.WorkingDirectory = $InstallDir
        $shortcut.Description = 'ZMType - Global Zh-to-En & English Polish Assistant'
        $shortcut.IconLocation = "$InstallExe,0"
        $shortcut.Save()
    }

    Write-Host "Launching $InstallExe..."
    if ($OpenApps) {
        Start-Process -FilePath $InstallExe -ArgumentList '--apps'
    } elseif ($OpenSettings) {
        Start-Process -FilePath $InstallExe -ArgumentList '--settings'
    } else {
        Start-Process -FilePath $InstallExe
    }
}
