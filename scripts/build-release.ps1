param(
    [string]$Version = "1.0.0",
    [string]$DotnetExe = "$env:USERPROFILE\.workbuddy\binaries\dotnet\dotnet.exe"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$csproj = Join-Path $repoRoot "src\CadDetailLibrary\CadDetailLibrary.csproj"
$stageRoot = Join-Path $repoRoot "artifacts\release_stage"
$bundleOut = Join-Path $stageRoot "CadDetailLibrary.bundle"
$distDir = Join-Path $repoRoot "dist"
$zipOut = Join-Path $distDir "AutoCAD-Detail-Library-v$Version.zip"

if (-not (Test-Path $DotnetExe)) {
    $DotnetExe = "dotnet"
}

Write-Host "==> 1. 编译双目标 Release (net48 + net8.0-windows)..." -ForegroundColor Cyan
& $DotnetExe build $csproj -c Release
if ($LASTEXITCODE -ne 0) { throw "编译失败" }

Write-Host "==> 2. 组装 CadDetailLibrary.bundle..." -ForegroundColor Cyan
if (Test-Path $stageRoot) { Remove-Item $stageRoot -Recurse -Force }
New-Item -ItemType Directory -Path (Join-Path $bundleOut "Contents\Windows\net48") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $bundleOut "Contents\Windows\net8") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $bundleOut "Contents\Windows\Library\Builtin") -Force | Out-Null

Copy-Item (Join-Path $repoRoot "bundle\CadDetailLibrary.bundle\PackageContents.xml") $bundleOut -Force

$net48Dir = Join-Path $repoRoot "src\CadDetailLibrary\bin\Release\net48"
Copy-Item (Join-Path $net48Dir "CadDetailLibrary.dll") (Join-Path $bundleOut "Contents\Windows\net48\") -Force

$net8Dir = Join-Path $repoRoot "src\CadDetailLibrary\bin\Release\net8.0-windows"
Copy-Item (Join-Path $net8Dir "CadDetailLibrary.dll") (Join-Path $bundleOut "Contents\Windows\net8\") -Force

$builtinSrc = Join-Path $repoRoot "src\CadDetailLibrary\BuiltinLibrary\*"
Copy-Item $builtinSrc (Join-Path $bundleOut "Contents\Windows\Library\Builtin\") -Recurse -Force

Copy-Item (Join-Path $repoRoot "scripts\一键安装.bat") $stageRoot -Force
Copy-Item (Join-Path $repoRoot "scripts\一键卸载.bat") $stageRoot -Force
Copy-Item (Join-Path $repoRoot "README.md") $stageRoot -Force

New-Item -ItemType Directory -Path $distDir -Force | Out-Null
if (Test-Path $zipOut) { Remove-Item $zipOut -Force }

Write-Host "==> 3. 生成发布压缩包: $zipOut" -ForegroundColor Cyan
Compress-Archive -Path (Join-Path $stageRoot "*") -DestinationPath $zipOut -Force
Write-Host "完成！发布包已生成: $zipOut" -ForegroundColor Green
