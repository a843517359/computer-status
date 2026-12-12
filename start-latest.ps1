param([switch]$Tray)
$ErrorActionPreference = 'Stop'
# A CMD launched from PowerShell 7 can pass its module directories to Windows PowerShell.
if ($PSVersionTable.PSEdition -eq 'Desktop' -and ($env:PSModulePath -split ';')[0] -ne "$PSHOME\Modules") {
    $env:PSModulePath = "$PSHOME\Modules;" + $env:PSModulePath
}
$taskRoot = [System.IO.Path]::GetFullPath($PSScriptRoot)

function Show-LaunchMessage {
    param([string]$Message, [System.Windows.Forms.MessageBoxIcon]$Icon = [System.Windows.Forms.MessageBoxIcon]::Information)
    [System.Windows.Forms.MessageBox]::Show($Message, '青衡 · 启动最新版本', [System.Windows.Forms.MessageBoxButtons]::OK, $Icon) | Out-Null
}

try {
    Add-Type -AssemblyName System.Windows.Forms
    $taskDist = Join-Path $taskRoot 'dist'
    if (-not $Tray) {
        $taskArchives = @(Get-ChildItem -LiteralPath $taskDist -Filter 'QingMonitor-*-win-x64.zip' -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -match '^QingMonitor-\d+\.\d+\.\d+(?:\.\d+)?-win-x64\.zip$' })
        if ($taskArchives.Count -eq 0) {
            & (Join-Path $taskRoot 'package.ps1') | Out-Null
        } else {
            & (Join-Path $taskRoot 'unpack-latest.ps1') | Out-Null
        }
    }
    $taskLatestDirectory = Join-Path $taskRoot '最新完整包'
    $taskManifestFile = Join-Path $taskLatestDirectory 'latest.json'
    if (-not (Test-Path -LiteralPath $taskManifestFile)) { throw '最新完整包的启动清单不存在，请重新生成完整包。' }
    $taskManifest = Get-Content -LiteralPath $taskManifestFile -Raw -Encoding UTF8 | ConvertFrom-Json
    if ([string]::IsNullOrWhiteSpace($taskManifest.ExecutablePath) -or -not [System.IO.Path]::IsPathRooted($taskManifest.ExecutablePath)) { throw '最新完整包的启动路径无效。' }
    $taskExecutable = [System.IO.Path]::GetFullPath($taskManifest.ExecutablePath)
    $taskLatestPrefix = [System.IO.Path]::GetFullPath($taskLatestDirectory).TrimEnd('\') + '\'
    if (-not $taskExecutable.StartsWith($taskLatestPrefix, [System.StringComparison]::OrdinalIgnoreCase) -or -not [string]::Equals([System.IO.Path]::GetFileName($taskExecutable), 'QingMonitor.exe', [System.StringComparison]::OrdinalIgnoreCase)) { throw '启动路径超出了项目内最新完整包目录。' }
    if (-not (Test-Path -LiteralPath $taskExecutable -PathType Leaf)) { throw '最新完整包中缺少 QingMonitor.exe。' }
    $taskExecutableDirectory = [System.IO.Path]::GetDirectoryName($taskExecutable)
    foreach ($taskRequired in @('QingMonitor.exe.config', 'sensors\LibreHardwareMonitorLib.dll')) {
        if (-not (Test-Path -LiteralPath (Join-Path $taskExecutableDirectory $taskRequired) -PathType Leaf)) { throw ('最新完整包缺少运行文件：' + $taskRequired) }
    }
    $taskRunning = @(Get-Process -Name QingMonitor -ErrorAction SilentlyContinue)
    if ($Tray -and $taskRunning.Count -gt 0) { return }
    $taskOtherRunning = @($taskRunning | Where-Object { [string]::IsNullOrWhiteSpace($_.Path) -or -not [string]::Equals($_.Path, $taskExecutable, [System.StringComparison]::OrdinalIgnoreCase) })
    if ($taskOtherRunning.Count -gt 0) {
        Show-LaunchMessage ('检测到其他目录的青衡仍在运行，或当前权限无法确认其版本。请先从青衡托盘菜单选择“退出青衡”，再双击启动。' + [Environment]::NewLine + [Environment]::NewLine + '最新版已准备好：' + [Environment]::NewLine + $taskExecutable)
        exit 0
    }
    if ($Tray) { Start-Process -FilePath $taskExecutable -WorkingDirectory $taskExecutableDirectory -ArgumentList '--tray' -WindowStyle Hidden }
    else { Start-Process -FilePath $taskExecutable -WorkingDirectory $taskExecutableDirectory -WindowStyle Normal }
} catch {
    Show-LaunchMessage ('无法准备最新完整包：' + [Environment]::NewLine + $_.Exception.Message) ([System.Windows.Forms.MessageBoxIcon]::Error)
    exit 1
}
