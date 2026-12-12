param([string]$OutputDirectory = '', [string]$ScreenshotDirectory = '')
$ErrorActionPreference = 'Stop'
$taskRoot = $PSScriptRoot
. (Join-Path $taskRoot 'sensor-build.ps1')
. (Join-Path $taskRoot 'smart-build.ps1')
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$output = if ($OutputDirectory) { [System.IO.Path]::GetFullPath($OutputDirectory) } else { Join-Path $taskRoot 'dist\qa-build' }
$screenshots = if ($ScreenshotDirectory) { [System.IO.Path]::GetFullPath($ScreenshotDirectory) } else { Join-Path $taskRoot 'dist\qa' }
New-Item -ItemType Directory -Force -Path $output | Out-Null
$sources = @(Get-ChildItem -LiteralPath (Join-Path $taskRoot 'src') -Filter '*.cs' | ForEach-Object FullName)
$sources += Join-Path $taskRoot 'tests\SmokeTests.cs'
$sources += Join-Path $taskRoot 'tests\ProcessRankingChecks.cs'
$sources += Join-Path $taskRoot 'tests\EmbeddedSensorChecks.cs'
$sources += Join-Path $taskRoot 'tests\TypographyChecks.cs'
$sources += Join-Path $taskRoot 'tests\HoverDetailsChecks.cs'
$sources += Join-Path $taskRoot 'tests\ProcessNetworkReaderChecks.cs'
$sources += Join-Path $taskRoot 'tests\SmartDiskChecks.cs'
$sources += Join-Path $taskRoot 'tests\OverlayResizeChecks.cs'
$sources += Join-Path $taskRoot 'tests\ReviewStateChecks.cs'
$sources += Join-Path $taskRoot 'tests\CollectorReviewChecks.cs'
$sources += Join-Path $taskRoot 'tests\ReviewUiChecks.cs'
$sources += Join-Path $taskRoot 'tests\UpgradeChecks.cs'
$sources += Join-Path $taskRoot 'tests\GpuChecks.cs'
$sources += Join-Path $taskRoot 'tests\TemperatureChecks.cs'
$sources += Join-Path $taskRoot 'tests\MonitorChecks.cs'
$sources += Join-Path $taskRoot 'tests\DiskActivityChecks.cs'
$sources += Join-Path $taskRoot 'tests\DiskHealthChecks.cs'
$sources += Join-Path $taskRoot 'tests\NetworkQualityChecks.cs'
$sources += Join-Path $taskRoot 'tests\FeatureChecks.cs'
& $compiler /nologo /target:exe /main:QingMonitor.SmokeTests /optimize+ /platform:x64 /codepage:65001 "/out:$output\SmokeTests.exe" "/win32manifest:$taskRoot\app.manifest" "/reference:$taskRoot\vendor\runtime\LibreHardwareMonitorLib.dll" /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Management.dll /reference:System.Web.Extensions.dll $sources
if ($LASTEXITCODE -ne 0) { throw '测试编译失败。' }
Copy-SensorRuntime -TaskRoot $taskRoot -OutputDirectory $output -ExecutableName 'SmokeTests.exe'
Copy-SmartRuntime -TaskRoot $taskRoot -OutputDirectory $output
& (Join-Path $output 'SmokeTests.exe') --out $screenshots
if ($LASTEXITCODE -ne 0) { throw '验证未通过。' }
& (Join-Path $taskRoot 'tests\ReleaseChecks.ps1') -OutputDirectory (Join-Path $screenshots 'release-checks')
