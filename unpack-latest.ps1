param([string]$ArchivePath = '')
$ErrorActionPreference = 'Stop'
$taskProject = [IO.Path]::GetFullPath($PSScriptRoot)
$taskLatestRoot = Join-Path $taskProject '最新完整包'
$taskManifestFile = Join-Path $taskLatestRoot 'latest.json'

function Test-TaskChildPath([string]$Candidate, [string]$Parent) {
    return [IO.Path]::GetFullPath($Candidate).StartsWith([IO.Path]::GetFullPath($Parent).TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)
}

function Test-PreparedPayload([string]$Directory, $Payload, $Names) {
    foreach ($file in $Payload) {
        $path = Join-Path $Directory $file.Path
        if (-not (Test-TaskChildPath $path $Directory) -or -not (Test-Path -LiteralPath $path -PathType Leaf)) { return $false }
        if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $file.Sha256) { return $false }
    }
    foreach ($name in 'sensors','tools','licenses','hardware') {
        $managed = Join-Path $Directory $name
        if (-not (Test-Path -LiteralPath $managed)) { continue }
        foreach ($file in Get-ChildItem -LiteralPath $managed -File -Recurse) {
            if (-not $Names.Contains($file.FullName.Substring($Directory.Length + 1).Replace('\','/'))) { return $false }
        }
    }
    return $true
}

function Expand-QingRelease {
    if (-not $ArchivePath) {
        $taskCandidates = @(Get-ChildItem -LiteralPath (Join-Path $taskProject 'dist') -Filter 'QingMonitor-*-win-x64.zip' -File -ErrorAction SilentlyContinue | ForEach-Object {
            if ($_.Name -match '^QingMonitor-(\d+\.\d+\.\d+(?:\.\d+)?)-win-x64\.zip$') {
                [pscustomobject]@{ File = $_; Version = [version]$Matches[1] }
            }
        } | Sort-Object -Property @{Expression='Version';Descending=$true}, @{Expression={$_.File.LastWriteTimeUtc};Descending=$true})
        if (-not $taskCandidates.Count) { throw '项目 dist 目录中没有完整发行包，请先运行 package.ps1。' }
        $ArchivePath = $taskCandidates[0].File.FullName
    }
    $taskArchive = Get-Item -LiteralPath ([IO.Path]::GetFullPath($ArchivePath))
    if ($taskArchive.Name -notmatch '^QingMonitor-(\d+\.\d+\.\d+(?:\.\d+)?)-win-x64\.zip$') { throw '发行包名称不是 QingMonitor-版本-win-x64.zip。' }
    $taskVersion = $Matches[1]
    [IO.Directory]::CreateDirectory($taskLatestRoot) | Out-Null
    $taskPrevious = $null
    if (Test-Path -LiteralPath $taskManifestFile) {
        try { $taskPrevious = Get-Content -LiteralPath $taskManifestFile -Raw -Encoding UTF8 | ConvertFrom-Json } catch { }
    }

    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $taskArchiveStream = [IO.File]::OpenRead($taskArchive.FullName)
    $taskZip = $null
    $taskStage = $null
    $taskPayload = New-Object System.Collections.Generic.List[object]
    try {
        $taskArchiveHash = (Get-FileHash -InputStream $taskArchiveStream -Algorithm SHA256).Hash.ToLowerInvariant()
        $taskArchiveStream.Position = 0
        $taskZip = [IO.Compression.ZipArchive]::new($taskArchiveStream, [IO.Compression.ZipArchiveMode]::Read, $true)
        $taskNames = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
        foreach ($taskEntry in $taskZip.Entries) {
            $taskName = $taskEntry.FullName.Replace('\', '/')
            if ($taskName.StartsWith('/') -or $taskName.Contains(':') -or ($taskName.Split('/') -contains '..')) { throw ('发行包包含越界路径：' + $taskName) }
            if ($taskName.EndsWith('/')) { continue }
            if (-not $taskNames.Add($taskName)) { throw ('发行包包含重复路径：' + $taskName) }
            if ($taskName -match '^(?i)data/' -or $taskName -eq '.upgrade-pending.json') { throw '完整包不应包含用户数据或升级状态。' }
            $taskStream = $taskEntry.Open()
            $taskAlgorithm = [Security.Cryptography.SHA256]::Create()
            try { $taskHash = [BitConverter]::ToString($taskAlgorithm.ComputeHash($taskStream)).Replace('-', '').ToLowerInvariant() }
            finally { $taskAlgorithm.Dispose(); $taskStream.Dispose() }
            $taskPayload.Add([pscustomobject]@{ Path = $taskName; Sha256 = $taskHash; Entry = $taskEntry })
        }
        foreach ($taskRequired in @('QingMonitor.exe','QingMonitor.exe.config','sensors/LibreHardwareMonitorLib.dll','hardware/PawnIO_setup.exe','THIRD_PARTY_NOTICES.md')) {
            if (-not $taskNames.Contains($taskRequired)) { throw ('完整包缺少：' + $taskRequired) }
        }
        if ([version]$taskVersion -ge [version]'1.5.0') {
            foreach ($taskRequired in @('smartmontools-lock.json','tools/smartmontools/smartctl.exe','tools/smartmontools/drivedb.h','tools/smartmontools/COPYING.txt','tools/smartmontools/source/smartmontools-7.5.tar.gz')) {
                if (-not $taskNames.Contains($taskRequired)) { throw ('完整包缺少硬盘检查组件：' + $taskRequired) }
            }
        }
        $taskBase = [IO.Path]::GetFileNameWithoutExtension($taskArchive.Name)
        $taskDestination = Join-Path $taskLatestRoot $taskBase
        $taskHashedName = $taskBase + '-' + $taskArchiveHash.Substring(0, 8)
        $taskReused = $false
        $taskPattern = '^' + [Regex]::Escape($taskHashedName) + '(?:-\d+)?$'
        $taskPrepared = @(Get-ChildItem -LiteralPath $taskLatestRoot -Directory | Where-Object {
            $_.Name -eq $taskBase -or $_.Name -match $taskPattern
        } | Sort-Object @{Expression={ if ($taskPrevious -and $_.FullName -eq $taskPrevious.Directory) { 0 } else { 1 } }},Name)
        foreach ($taskCandidate in $taskPrepared) {
            if (Test-PreparedPayload $taskCandidate.FullName $taskPayload $taskNames) {
                $taskDestination = $taskCandidate.FullName
                $taskReused = $true
                break
            }
        }
        if (-not $taskReused -and (Test-Path -LiteralPath $taskDestination)) {
            $taskDestination = Join-Path $taskLatestRoot $taskHashedName
            if (Test-Path -LiteralPath $taskDestination) { $taskDestination += '-' + [DateTime]::UtcNow.Ticks }
        }
        $taskDataSource = $null
        if (-not $taskReused) {
            $taskStage = Join-Path $taskLatestRoot ('.unpack-' + [Guid]::NewGuid().ToString('N'))
            [IO.Directory]::CreateDirectory($taskStage) | Out-Null
            foreach ($taskFile in $taskPayload) {
                $taskTarget = [IO.Path]::GetFullPath((Join-Path $taskStage $taskFile.Path))
                if (-not (Test-TaskChildPath $taskTarget $taskStage)) { throw '解压目标超出项目临时目录。' }
                [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($taskTarget)) | Out-Null
                $taskInput = $taskFile.Entry.Open()
                $taskOutput = [IO.File]::Open($taskTarget, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
                try { $taskInput.CopyTo($taskOutput) } finally { $taskOutput.Dispose(); $taskInput.Dispose() }
                if ((Get-FileHash -LiteralPath $taskTarget -Algorithm SHA256).Hash.ToLowerInvariant() -ne $taskFile.Sha256) { throw ('解压文件校验失败：' + $taskFile.Path) }
            }
            # Copy the previous portable data into the new version; leave the running
            # version and its files in place. No app is stopped or launched here.
            $taskDataCandidates = New-Object System.Collections.Generic.List[string]
            if ($taskPrevious -and $taskPrevious.ExecutablePath -and (Test-TaskChildPath $taskPrevious.ExecutablePath $taskLatestRoot)) {
                $taskPreviousData = Join-Path ([IO.Path]::GetDirectoryName($taskPrevious.ExecutablePath)) 'data'
                if ([IO.Path]::GetDirectoryName([IO.Path]::GetDirectoryName($taskPreviousData)) -eq $taskLatestRoot) { $taskDataCandidates.Add($taskPreviousData) }
            }
            # A prepared release may not have been started yet. Include older
            # project releases so the active instance's latest data is preserved.
            foreach ($taskRelease in @(Get-ChildItem -LiteralPath $taskLatestRoot -Directory -ErrorAction SilentlyContinue)) {
                $taskReleaseData = Join-Path $taskRelease.FullName 'data'
                if ($taskRelease.Name -match '^QingMonitor-\d+\.\d+\.\d+(?:\.\d+)?-win-x64(?:-[a-f0-9]{8}(?:-\d+)?)?$') { $taskDataCandidates.Add($taskReleaseData) }
            }
            foreach ($taskLegacy in @(Get-ChildItem -LiteralPath (Join-Path $taskProject 'dist') -Directory -ErrorAction SilentlyContinue)) {
                $taskLegacyData = Join-Path $taskLegacy.FullName 'data'
                if ($taskLegacy.Name -match '^QingMonitor-\d+\.\d+\.\d+(?:\.\d+)?-win-x64$') { $taskDataCandidates.Add($taskLegacyData) }
            }
            $taskLegacyData = Join-Path $taskProject 'dist\data'
            $taskDataCandidates.Add($taskLegacyData)
            $taskAllowedData = @($taskDataCandidates | Select-Object -Unique | Where-Object {
                $sourceDirectory = [IO.Path]::GetDirectoryName($_)
                ($sourceDirectory -eq (Join-Path $taskProject 'dist') -or [IO.Path]::GetFileName($sourceDirectory) -match '^QingMonitor-\d+\.\d+\.\d+(?:\.\d+)?-win-x64(?:-[a-f0-9]{8}(?:-\d+)?)?$') -and
                    ([IO.Directory]::Exists($sourceDirectory)) -and
                    -not ([IO.File]::GetAttributes($sourceDirectory) -band [IO.FileAttributes]::ReparsePoint)
            })
            $taskRecentData = @($taskAllowedData | Where-Object {
                [IO.Directory]::Exists($_) -and -not ([IO.File]::GetAttributes($_) -band [IO.FileAttributes]::ReparsePoint)
            } | ForEach-Object {
                $taskDataPath = $_
                $taskRecentFile = Get-ChildItem -LiteralPath $taskDataPath -File | Where-Object { $_.Name -in @('settings.json','network-quality.json','disk-health.json','replays.json') -or $_.Name -match '^(history|metrics|alerts)-\d{4}-\d{2}-\d{2}\.csv$' } | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
                if ($taskRecentFile) { [pscustomobject]@{ Path = $taskDataPath; Modified = $taskRecentFile.LastWriteTimeUtc } }
            } | Sort-Object Modified -Descending)
            if ($taskRecentData.Count) { $taskDataSource = $taskRecentData[0].Path }
            if ($taskDataSource) { Copy-Item -LiteralPath $taskDataSource -Destination (Join-Path $taskStage 'data') -Recurse -Force }
            # The previous version can keep recording until the new executable actually starts.
            # Keep this intent outside data so preparing another release cannot inherit it.
            if ([version]$taskVersion -ge [version]'1.8.0') {
                $taskSettings = Join-Path $taskStage 'data\settings.json'
                $taskBaseline = if ([IO.File]::Exists($taskSettings)) { (Get-FileHash -LiteralPath $taskSettings -Algorithm SHA256).Hash } else { '' }
                $taskStateHashes = @{}
                foreach ($taskStateName in @('network-quality.json','disk-health.json','replays.json')) {
                    $taskStateFile = Join-Path $taskStage ('data\' + $taskStateName)
                    $taskStateHashes[$taskStateName] = if ([IO.File]::Exists($taskStateFile)) { (Get-FileHash -LiteralPath $taskStateFile -Algorithm SHA256).Hash } else { '' }
                }
                $taskPending = [ordered]@{
                    Sources = @($taskAllowedData | ForEach-Object { [IO.Path]::GetDirectoryName($_).Substring($taskProject.Length + 1) })
                    SettingsHash = $taskBaseline
                    StateHashes = $taskStateHashes
                }
                [IO.File]::WriteAllText((Join-Path $taskStage '.upgrade-pending.json'), ($taskPending | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
            }
            if (-not (Test-TaskChildPath $taskStage $taskLatestRoot) -or -not (Test-TaskChildPath $taskDestination $taskLatestRoot)) { throw '发布目录超出预期的项目目录。' }
            [IO.Directory]::Move($taskStage, $taskDestination)
        }
    } finally {
        if ($taskZip) { $taskZip.Dispose() }
        $taskArchiveStream.Dispose()
        if ($taskStage -and [IO.Directory]::Exists($taskStage) -and
            [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($taskStage)) -eq $taskLatestRoot -and
            [IO.Path]::GetFileName($taskStage) -match '^\.unpack-[a-f0-9]{32}$') {
            Remove-Item -LiteralPath $taskStage -Recurse -Force
        }
    }

    $taskResult = [ordered]@{
        Version = $taskVersion; ArchivePath = $taskArchive.FullName; ArchiveSha256 = $taskArchiveHash
        Directory = $taskDestination; ExecutablePath = (Join-Path $taskDestination 'QingMonitor.exe')
        Reused = $taskReused; PreservedDataFrom = $taskDataSource; UpdatedAt = [DateTimeOffset]::Now.ToString('o')
    }
    $taskManifestTemp = $taskManifestFile + '.tmp'
    [IO.File]::WriteAllText($taskManifestTemp, ($taskResult | ConvertTo-Json -Depth 6), [Text.UTF8Encoding]::new($false))
    if (Test-Path -LiteralPath $taskManifestFile) { [IO.File]::Replace($taskManifestTemp, $taskManifestFile, $taskManifestFile + '.bak') } else { [IO.File]::Move($taskManifestTemp, $taskManifestFile) }
    [pscustomobject]$taskResult
}

# Serialize directory selection, data copying and publication of the pointer.
$taskDigest = [Security.Cryptography.SHA256]::Create()
try { $taskLockId = [BitConverter]::ToString($taskDigest.ComputeHash([Text.Encoding]::UTF8.GetBytes($taskProject.ToUpperInvariant()))).Replace('-', '') }
finally { $taskDigest.Dispose() }
$taskMutex = New-Object System.Threading.Mutex($false, ('Local\QingMonitor.Unpack.' + $taskLockId))
$taskLocked = $false
try {
    try { $taskLocked = $taskMutex.WaitOne(60000) } catch [Threading.AbandonedMutexException] { $taskLocked = $true }
    if (-not $taskLocked) { throw '另一次发行包准备仍未完成，请稍后重试。' }
    Expand-QingRelease
} finally {
    if ($taskLocked) { $taskMutex.ReleaseMutex() }
    $taskMutex.Dispose()
}
