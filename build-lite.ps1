param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64"
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

$publishRoot = Join-Path $root "publish"
$publishDir = Join-Path $publishRoot "lite-$Runtime"
$artifactsDir = Join-Path $root "artifacts"
$versionFile = Join-Path $root "VERSION.txt"

$version = "1.0.0"
if (Test-Path $versionFile) {
    $version = (Get-Content $versionFile | Select-Object -First 1).Trim()
}

$versionParts = (($version -split '-')[0]) -split '\.'
$assemblyVersion = "$($versionParts[0]).$($versionParts[1]).$($versionParts[2]).0"

Write-Host "Building OmenCore.Lite $version ($Configuration/$Runtime)" -ForegroundColor Cyan

if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
if (-not (Test-Path $publishRoot)) { New-Item $publishRoot -ItemType Directory | Out-Null }
if (-not (Test-Path $artifactsDir)) { New-Item $artifactsDir -ItemType Directory | Out-Null }

$liteProject = "src/OmenCore.Lite/OmenCore.Lite.csproj"

$dotnetCmd = "dotnet"
$sdkList = & dotnet --list-sdks 2>$null
if (-not $sdkList) {
    $userInstall = Join-Path $env:LOCALAPPDATA "Microsoft\dotnet\dotnet.exe"
    if (Test-Path $userInstall) {
        $dotnetCmd = $userInstall
    } else {
        throw "No .NET 8 SDK found. Install it from https://dotnet.microsoft.com/download/dotnet/8.0 and re-run."
    }
}

$publishArgs = @(
    "publish",
    $liteProject,
    "--configuration", $Configuration,
    "-r", $Runtime,
    "--self-contained", "true",
    "-p:PublishTrimmed=false",
    "-p:IncludeNativeLibrariesForSelfExtract=true",
    "-p:EnableCompressionInSingleFile=true",
    "-p:PublishSingleFile=true",
    "-p:IncludeAllContentForSelfExtract=true",
    "-p:Version=$version",
    "-p:AssemblyVersion=$assemblyVersion",
    "-p:FileVersion=$assemblyVersion",
    "-o", $publishDir
)

Write-Host "Publishing standalone single-file OmenCoreLite.exe..." -ForegroundColor Yellow
& $dotnetCmd @publishArgs
if ($LASTEXITCODE -ne 0) {
    throw "OmenCore.Lite publish failed with exit code $LASTEXITCODE"
}

# The hardware worker (LibreHardwareMonitor, out of process so a native crash cannot take Lite down)
# ships beside OmenCoreLite.exe; HardwareWorkerClient looks for it in the exe's own folder first.
Write-Host "Publishing OmenCore.HardwareWorker.exe..." -ForegroundColor Yellow
$workerArgs = @(
    "publish",
    "src/OmenCore.HardwareWorker/OmenCore.HardwareWorker.csproj",
    "--configuration", $Configuration,
    "-r", $Runtime,
    "--self-contained", "true",
    "-p:PublishTrimmed=false",
    "-p:PublishSingleFile=true",
    "-p:IncludeNativeLibrariesForSelfExtract=true",
    "-p:EnableCompressionInSingleFile=true",
    "-p:Version=$version",
    "-p:AssemblyVersion=$assemblyVersion",
    "-p:FileVersion=$assemblyVersion",
    "-o", $publishDir
)
& $dotnetCmd @workerArgs
if ($LASTEXITCODE -ne 0) {
    throw "OmenCore.HardwareWorker publish failed with exit code $LASTEXITCODE"
}
# Single-file publish leaves debug symbols beside the exes; they are not needed to run.
Get-ChildItem $publishDir -Filter *.pdb | Remove-Item -Force

$zipPath = Join-Path $artifactsDir "OmenCoreLite-$version-$Runtime.zip"
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Compress-Archive -Path (Join-Path $publishDir '*') -DestinationPath $zipPath

$hash = (Get-FileHash $zipPath -Algorithm SHA256).Hash
Set-Content -Path "$zipPath.sha256" -Value "$hash  $([IO.Path]::GetFileName($zipPath))" -NoNewline

# Setup.exe (Inno Setup 6). Looked up in the per-user and machine-wide install folders, or on PATH.
$iscc = @(
    (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"),
    (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"),
    (Join-Path $env:ProgramFiles "Inno Setup 6\ISCC.exe")
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $iscc) { $iscc = (Get-Command iscc -ErrorAction SilentlyContinue).Source }

$setupPath = $null
$setupHash = $null
if ($iscc) {
    Write-Host "Compiling Setup.exe with Inno Setup..." -ForegroundColor Yellow
    & $iscc /Q "/DMyAppVersion=$version" "/DSourceDir=$publishDir" "/DOutputDir=$artifactsDir" (Join-Path $root "installer\OmenCoreLite.iss")
    if ($LASTEXITCODE -ne 0) {
        throw "Inno Setup failed with exit code $LASTEXITCODE"
    }
    $setupPath = Join-Path $artifactsDir "OmenCoreLite-$version-Setup.exe"
    $setupHash = (Get-FileHash $setupPath -Algorithm SHA256).Hash
    Set-Content -Path "$setupPath.sha256" -Value "$setupHash  $([IO.Path]::GetFileName($setupPath))" -NoNewline
} else {
    Write-Host "Inno Setup 6 not found: skipping Setup.exe (winget install JRSoftware.InnoSetup)" -ForegroundColor DarkYellow
}

Write-Host ""
Write-Host "[OK] Standalone executable built at: $publishDir\OmenCoreLite.exe" -ForegroundColor Green
Write-Host "[OK] Portable ZIP created at:        $zipPath" -ForegroundColor Green
Write-Host "[OK] SHA256:                         $hash" -ForegroundColor Green
if ($setupPath) {
    Write-Host "[OK] Setup created at:               $setupPath" -ForegroundColor Green
    Write-Host "[OK] Setup SHA256:                   $setupHash" -ForegroundColor Green
}
