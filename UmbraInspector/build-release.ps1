[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$OutputDir = "releases",
    [string]$Version = ""
)

$ErrorActionPreference = "Stop"

$projectRoot = $PSScriptRoot
$csprojPath = Join-Path $projectRoot "UmbraInspector.csproj"

if (-not (Test-Path $csprojPath)) {
    throw "Could not find UmbraInspector.csproj at $csprojPath"
}

# Read version from csproj if not explicitly provided
if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$csprojXml = Get-Content -Path $csprojPath
    $Version = ($csprojXml.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1)
    if ([string]::IsNullOrWhiteSpace($Version)) {
        $Version = "0.0.0.0"
    }
}

Write-Host "=== UmbraInspector Clean Release Build (v$Version) ===" -ForegroundColor Cyan

# 1. Clean previous build artifacts
foreach ($dir in @("bin", "obj", "dist")) {
    $fullDir = Join-Path $projectRoot $dir
    if (Test-Path $fullDir) {
        Write-Host "Removing $dir..." -ForegroundColor DarkGray
        Remove-Item -Path $fullDir -Recurse -Force
    }
}

# 2. Clean Release build
Write-Host "Building $Configuration..." -ForegroundColor Cyan
dotnet build $csprojPath -c $Configuration --no-incremental
if ($LASTEXITCODE -ne 0) {
    throw "dotnet build failed with exit code $LASTEXITCODE"
}

$distDir = Join-Path $projectRoot "dist\win-x64"
if (-not (Test-Path $distDir)) {
    throw "Expected build output directory not found: $distDir"
}

# 3. Verify essential Dalamud plugin files
$requiredFiles = @(
    "UmbraInspector.dll",
    "UmbraInspector.json",
    "Assets\target.wav"
)
foreach ($rel in $requiredFiles) {
    $checkPath = Join-Path $distDir $rel
    if (-not (Test-Path $checkPath)) {
        throw "Required release file missing: $checkPath"
    }
}

# 4. Package release zip (excluding .pdb and any nested .zip files)
$resolvedOutputDir = if ([System.IO.Path]::IsPathRooted($OutputDir)) { $OutputDir } else { Join-Path $projectRoot $OutputDir }
New-Item -ItemType Directory -Path $resolvedOutputDir -Force | Out-Null

$zipName = "UmbraInspector-v$Version.zip"
$zipPath = Join-Path $resolvedOutputDir $zipName
if (Test-Path $zipPath) {
    Remove-Item -Path $zipPath -Force
}

$stageDir = Join-Path ([System.IO.Path]::GetTempPath()) ("UmbraInspector_stage_" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $stageDir -Force | Out-Null

try {
    $filesToPack = Get-ChildItem -Path $distDir -Recurse -File | Where-Object {
        $_.Extension -notin @(".pdb", ".zip")
    }

    foreach ($file in $filesToPack) {
        $relPath = [System.IO.Path]::GetRelativePath($distDir, $file.FullName)
        $destPath = Join-Path $stageDir $relPath
        $destParent = Split-Path -Path $destPath -Parent
        if (-not (Test-Path $destParent)) {
            New-Item -ItemType Directory -Path $destParent -Force | Out-Null
        }
        Copy-Item -Path $file.FullName -Destination $destPath -Force
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $stageDir,
        $zipPath,
        [System.IO.Compression.CompressionLevel]::Optimal,
        $false
    )

    $zipInfo = Get-Item -Path $zipPath
    $sizeMb = [Math]::Round($zipInfo.Length / 1MB, 2)
    Write-Host ""
    Write-Host "Release archive created successfully:" -ForegroundColor Green
    Write-Host "  Path:  $($zipInfo.FullName)"
    Write-Host "  Files: $($filesToPack.Count)"
    Write-Host "  Size:  $sizeMb MB"
}
finally {
    if (Test-Path $stageDir) {
        Remove-Item -Path $stageDir -Recurse -Force
    }
}
