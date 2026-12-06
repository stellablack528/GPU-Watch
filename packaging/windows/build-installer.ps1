[CmdletBinding()]
param([switch]$SkipPublish)
$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
[xml]$project = Get-Content -LiteralPath (Join-Path $repoRoot 'src\GpuWatch.App\GpuWatch.App.csproj')
$version = [string]$project.Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Expected a three-part release version.' }
$dist = Join-Path $repoRoot 'dist'
$package = Join-Path $dist "GPUWatch-v$version-Windows-x64"
New-Item -ItemType Directory -Path $dist -Force | Out-Null
if (-not $SkipPublish) {
    if (Test-Path -LiteralPath $package) { throw 'Use a fresh dist folder to avoid stale package files.' }
    & dotnet publish (Join-Path $repoRoot 'src\GpuWatch.App\GpuWatch.App.csproj') -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o $package
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed: $LASTEXITCODE" }
}
foreach ($name in @('GPUWatch.exe','GPUWatch.dll','coreclr.dll','hostfxr.dll','System.Windows.Forms.dll','GPUWatch.runtimeconfig.json')) {
    if (-not (Test-Path -LiteralPath (Join-Path $package $name))) { throw "Incomplete self-contained package: $name" }
}
Copy-Item -LiteralPath (Join-Path $repoRoot 'LICENSE'),(Join-Path $repoRoot 'packaging\windows\使用说明.txt') -Destination $package -Force
$candidates = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 7\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 7\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 7\ISCC.exe"
)
$iscc = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Install Inno Setup from https://jrsoftware.org/isdl.php' }
& $iscc "/DAppVersion=$version" "/DAppSourceDir=$package" "/DOutputDir=$dist" (Join-Path $PSScriptRoot 'GPUWatch.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed: $LASTEXITCODE" }
$zip = Join-Path $dist "GPUWatch-v$version-Windows-x64.zip"
if (Test-Path -LiteralPath $zip) { throw 'Portable ZIP already exists; use a fresh dist folder.' }
Compress-Archive -Path "$package\*" -DestinationPath $zip -CompressionLevel Optimal
$installer = Join-Path $dist "GPUWatch-v$version-Windows-x64-Setup.exe"
$lines = @($installer,$zip) | ForEach-Object { (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + [IO.Path]::GetFileName($_) }
[IO.File]::WriteAllLines((Join-Path $dist "GPUWatch-v$version-SHA256SUMS.txt"),$lines,[Text.UTF8Encoding]::new($false))
Write-Output "Installer: $installer"
