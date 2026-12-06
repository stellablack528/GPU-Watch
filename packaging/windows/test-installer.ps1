$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
[xml]$project = Get-Content -LiteralPath "$repoRoot\src\GpuWatch.App\GpuWatch.App.csproj"
$version = [string]$project.Project.PropertyGroup.Version
$setup = "$repoRoot\dist\GPUWatch-v$version-Windows-x64-Setup.exe"
$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('gpuwatch-installer-' + [guid]::NewGuid().ToString('N'))
$install = Join-Path $testRoot 'app'
$group = 'GPU Watch Installer Test ' + [guid]::NewGuid().ToString('N')
New-Item -ItemType Directory -Path $testRoot -Force | Out-Null
$args = @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-',"/DIR=`"$install`"","/GROUP=`"$group`"",'/TASKS=""',"/LOG=`"$testRoot\install.log`"")
for ($attempt=0; $attempt -lt 2; $attempt++) {
    $p = Start-Process -FilePath $setup -ArgumentList $args -WindowStyle Hidden -PassThru -Wait
    if ($p.ExitCode -ne 0) { throw "Install/reinstall failed: $($p.ExitCode)" }
}
if (-not (Test-Path -LiteralPath "$install\GPUWatch.exe")) { throw 'Application not installed.' }
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) "$group\GPU Watch.lnk"
$shell = New-Object -ComObject WScript.Shell
$link = $shell.CreateShortcut($shortcut)
if ($link.TargetPath -ne "$install\GPUWatch.exe" -or $link.WorkingDirectory -ne $install) { throw 'Start menu shortcut target is incorrect.' }
$runtime = Get-Content -Raw -LiteralPath "$install\GPUWatch.runtimeconfig.json" | ConvertFrom-Json
if (-not $runtime.runtimeOptions.includedFrameworks) { throw 'Expected bundled .NET runtime.' }
$exeVersion = (Get-Item -LiteralPath "$install\GPUWatch.exe").VersionInfo.ProductVersion
if ($exeVersion -notlike "$version*") { throw 'Installed application version mismatch.' }
$data = Join-Path $env:LOCALAPPDATA 'GPUWatch'
New-Item -ItemType Directory -Path $data -Force | Out-Null
$marker = Join-Path $data ('installer-test-' + [guid]::NewGuid().ToString('N') + '.txt')
try {
    'preserve' | Set-Content -LiteralPath $marker
    $p = Start-Process -FilePath "$install\unins000.exe" -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -WindowStyle Hidden -PassThru -Wait
    if ($p.ExitCode -ne 0 -or (Test-Path -LiteralPath "$install\GPUWatch.exe")) { throw 'Uninstall failed.' }
    if ((Get-Content -LiteralPath $marker) -ne 'preserve') { throw 'Uninstall changed the recording data.' }
    if (Test-Path -LiteralPath $shortcut) { throw 'Uninstall left the start-menu shortcut behind.' }
} finally { if (Test-Path -LiteralPath $marker) { Remove-Item -LiteralPath $marker } }
Write-Output 'PASS install, reinstall, bundled runtime, start-menu shortcut, uninstall and preserved recording data'
