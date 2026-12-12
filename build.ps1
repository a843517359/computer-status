param([string]$OutputDirectory = '')
$ErrorActionPreference = 'Stop'
$taskRoot = $PSScriptRoot
. (Join-Path $taskRoot 'sensor-build.ps1')
. (Join-Path $taskRoot 'smart-build.ps1')
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { throw '需要 Windows 自带的 .NET Framework 4.x 编译器。' }
$output = if ($OutputDirectory) { [System.IO.Path]::GetFullPath($OutputDirectory) } else { Join-Path $taskRoot 'dist' }
New-Item -ItemType Directory -Force -Path $output | Out-Null
$sources = @(Get-ChildItem -LiteralPath (Join-Path $taskRoot 'src') -Filter '*.cs' | ForEach-Object FullName)
& $compiler /nologo /target:winexe /optimize+ /platform:x64 /codepage:65001 "/out:$output\QingMonitor.exe" "/win32manifest:$taskRoot\app.manifest" "/win32icon:$taskRoot\assets\qing.ico" "/reference:$taskRoot\vendor\runtime\LibreHardwareMonitorLib.dll" /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Management.dll /reference:System.Web.Extensions.dll $sources
if ($LASTEXITCODE -ne 0) { throw '编译失败。' }
Copy-SensorRuntime -TaskRoot $taskRoot -OutputDirectory $output -ExecutableName 'QingMonitor.exe'
Copy-SmartRuntime -TaskRoot $taskRoot -OutputDirectory $output
foreach ($taskDoc in @('README.md', 'RESEARCH.md', 'LICENSE', 'VALIDATION.md', 'THIRD_PARTY_NOTICES.md')) {
    $taskDocPath = Join-Path $taskRoot $taskDoc
    if (Test-Path -LiteralPath $taskDocPath) { Copy-Item -LiteralPath $taskDocPath -Destination $output }
}
Write-Output "已生成 $output\QingMonitor.exe"
