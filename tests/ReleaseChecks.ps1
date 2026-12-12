param([Parameter(Mandatory = $true)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot -Parent
$outputRoot = [IO.Path]::GetFullPath($OutputDirectory).TrimEnd('\')
$runName = 'release-check-' + [Guid]::NewGuid().ToString('N')
$fixture = Join-Path $outputRoot $runName
[IO.Directory]::CreateDirectory($fixture) | Out-Null

function Assert-Release([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}
function Write-FixtureFile([string]$File, [string]$Text) {
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($File)) | Out-Null
    [IO.File]::WriteAllText($File, $Text, [Text.UTF8Encoding]::new($true))
}
function Test-PortableRelease {
    foreach ($name in 'package.ps1','unpack-latest.ps1','start-latest.ps1') {
        Copy-Item -LiteralPath (Join-Path $project $name) -Destination $fixture
    }
    # The real packaging, unpacking and launcher code uses inert text payloads.
    $buildStub = {
        param([string]$OutputDirectory)
        foreach ($file in Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'inputs') -Recurse -File) {
            $name = $file.FullName.Substring((Join-Path $PSScriptRoot 'inputs').Length + 1)
            $destination = Join-Path $OutputDirectory $name
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination)) | Out-Null
            [IO.File]::Copy($file.FullName, $destination)
        }
    }
    Write-FixtureFile (Join-Path $fixture 'build.ps1') $buildStub.ToString()
    $inputs = Join-Path $fixture 'inputs'
    foreach ($member in 'QingMonitor.exe','QingMonitor.exe.config','README.md','RESEARCH.md','LICENSE','VALIDATION.md','THIRD_PARTY_NOTICES.md','PawnIO-NOTICE.txt','sensors-lock.json','smartmontools-lock.json','sensors/LibreHardwareMonitorLib.dll','hardware/PawnIO_setup.exe','tools/smartmontools/smartctl.exe','tools/smartmontools/drivedb.h','tools/smartmontools/COPYING.txt','tools/smartmontools/source/smartmontools-7.5.tar.gz') {
        Write-FixtureFile (Join-Path $inputs $member) "Inert fixture: $member"
    }
    $dirtyBuild = Join-Path $fixture 'build-output'
    Write-FixtureFile (Join-Path $dirtyBuild 'sensors/obsolete.dll') 'fixture stale DLL'
    Write-FixtureFile (Join-Path $dirtyBuild 'tools/obsolete.exe') 'fixture stale tool'
    $package = Join-Path $fixture 'package.ps1'
    $unpack = Join-Path $fixture 'unpack-latest.ps1'
    $first = & $package -OutputDirectory $dirtyBuild
    Assert-Release (-not $first.Reused) 'First payload must be freshly prepared.'
    $oldArchiveDir = Join-Path $fixture 'archive-a'
    [IO.Directory]::CreateDirectory($oldArchiveDir) | Out-Null
    $oldArchive = Join-Path $oldArchiveDir ([IO.Path]::GetFileName($first.ArchivePath))
    Copy-Item -LiteralPath $first.ArchivePath -Destination $oldArchive
    Write-FixtureFile (Join-Path $first.Directory 'data/settings.json') '{"revision":"A"}'
    Write-FixtureFile (Join-Path $first.Directory 'data/network-quality.json') '{"Options":{}}'
    Write-FixtureFile (Join-Path $inputs 'README.md') 'Fixture build B, same version.'
    $second = & $package -OutputDirectory $dirtyBuild
    Assert-Release ($first.ArchiveSha256 -ne $second.ArchiveSha256 -and $first.Directory -ne $second.Directory) 'Distinct payload B needs its own directory.'
    $settings = Join-Path $second.Directory 'data/settings.json'
    Assert-Release ([IO.File]::ReadAllText($settings) -eq '{"revision":"A"}') 'New directory must inherit prior portable settings.'
    $pending = Join-Path $second.Directory '.upgrade-pending.json'
    $pendingText = [IO.File]::ReadAllText($pending)
    $handoff = $pendingText | ConvertFrom-Json
    $networkData = Join-Path $second.Directory 'data/network-quality.json'
    Assert-Release ($handoff.StateHashes.'network-quality.json' -eq (Get-FileHash -LiteralPath $networkData -Algorithm SHA256).Hash -and
        $handoff.StateHashes.'disk-health.json' -eq '' -and $handoff.StateHashes.'replays.json' -eq '') 'Feature state hashes must reflect the files copied to the release.'
    $oldRelative = $first.Directory.Substring($fixture.Length + 1)
    Assert-Release ($handoff.Sources -contains $oldRelative -and $handoff.SettingsHash -eq (Get-FileHash -LiteralPath $settings -Algorithm SHA256).Hash) 'First preparation must record a relative source and the initial settings digest.'
    Write-FixtureFile $settings '{"revision":"B"}'
    $savedTime = [IO.File]::GetLastWriteTimeUtc($settings)
    $latest = [IO.Path]::GetDirectoryName($second.Directory)
    $repeat = & $unpack
    Assert-Release ($repeat.Reused -and $repeat.Directory -eq $second.Directory -and @(Get-ChildItem -LiteralPath $latest -Directory).Count -eq 2) 'Repeating identical B must reuse the hash-suffixed directory.'
    Assert-Release ([IO.File]::GetLastWriteTimeUtc($settings) -eq $savedTime -and [IO.File]::ReadAllText($settings) -eq '{"revision":"B"}') 'Repeat must preserve the contents and mtime of edited data.'
    Assert-Release ([IO.File]::ReadAllText($pending) -eq $pendingText) 'Repeating preparation must preserve the initial handoff baseline.'
    [IO.File]::Delete($pending)
    $used = & $unpack
    Assert-Release ($used.Reused -and -not [IO.File]::Exists($pending)) 'Reusing a previously started release must not rearm the handoff.'
    $zip = [IO.Compression.ZipFile]::OpenRead($second.ArchivePath)
    try {
        $members = @($zip.Entries | ForEach-Object { $_.FullName.Replace('\','/') })
        Assert-Release ($members -contains 'tools/smartmontools/smartctl.exe' -and -not ($members -match 'obsolete')) 'Dirty build output leaked into the archive or a required file was omitted.'
    } finally { $zip.Dispose() }
    Write-FixtureFile (Join-Path $second.Directory 'sensors/LibreHardwareMonitorLib.dll') 'fixture modified after extraction'
    $repaired = & $unpack
    Assert-Release (-not $repaired.Reused -and $repaired.Directory -ne $second.Directory) 'Damaged prepared files must not be reused or overwritten.'
    Assert-Release ([IO.File]::ReadAllText((Join-Path $repaired.Directory 'sensors/LibreHardwareMonitorLib.dll')) -eq 'Inert fixture: sensors/LibreHardwareMonitorLib.dll') 'Repaired payload must match the archive.'
    Assert-Release ([IO.File]::ReadAllText((Join-Path $second.Directory 'sensors/LibreHardwareMonitorLib.dll')) -eq 'fixture modified after extraction') 'Old payload was overwritten.'
    $rollback = & $unpack -ArchivePath $oldArchive
    Assert-Release ($rollback.Reused -and $rollback.Directory -eq $first.Directory) 'A must still resolve to its original payload.'
    $repeat = & $unpack
    $pointer = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $latest 'latest.json') | ConvertFrom-Json
    Assert-Release ($repeat.Reused -and $repeat.Directory -eq $repaired.Directory -and $pointer.ExecutablePath -eq $repaired.ExecutablePath -and $pointer.ArchiveSha256 -eq $second.ArchiveSha256) 'Latest pointer failed to reuse the already repaired payload.'

    $captured = New-Object System.Collections.ArrayList
    function Get-Process { [CmdletBinding()]param([string]$Name) }
    function Start-Process {
        param($FilePath,$WorkingDirectory,$ArgumentList,$WindowStyle)
        [void]$captured.Add(@{ File = $FilePath; Arguments = $ArgumentList; Directory = $WorkingDirectory })
    }
    & (Join-Path $fixture 'start-latest.ps1') -Tray
    Assert-Release ($captured.Count -eq 1 -and $captured[0].File -eq $repaired.ExecutablePath -and $captured[0].Directory -eq $repaired.Directory -and $captured[0].Arguments -eq '--tray') 'Tray launcher must select latest pointer and pass --tray.'
    Write-Output 'PASS Portable releases: clean archive, A/B/B reuse, preserved data, damaged suffix, rollback and tray launcher.'
}

function Test-SensorLock {
    $copyRoot = Join-Path $fixture 'sensor-copy'
    $copyVendor = Join-Path $copyRoot 'vendor'
    [IO.Directory]::CreateDirectory($copyVendor) | Out-Null
    foreach ($name in 'runtime','hardware','licenses','sensors-lock.json','PawnIO-NOTICE.txt') {
        Copy-Item -LiteralPath (Join-Path (Join-Path $project 'vendor') $name) -Destination $copyVendor -Recurse
    }
    Write-FixtureFile (Join-Path $copyVendor 'runtime/UnlistedFixture.dll') 'extra test payload'
    . (Join-Path $project 'sensor-build.ps1')
    $sensorOutput = Join-Path $copyRoot 'output'
    Copy-SensorRuntime -TaskRoot $copyRoot -OutputDirectory $sensorOutput -ExecutableName 'Fixture.exe'
    Assert-Release (-not [IO.File]::Exists((Join-Path $sensorOutput 'sensors/UnlistedFixture.dll'))) 'Unlisted sensor DLL must not be copied.'
    Write-FixtureFile (Join-Path $copyVendor 'runtime/LibreHardwareMonitorLib.dll') 'controlled fixture mismatch'
    $rejected = $false
    try { Copy-SensorRuntime -TaskRoot $copyRoot -OutputDirectory $sensorOutput -ExecutableName 'Fixture.exe' }
    catch { if ($_.Exception.Message -notmatch 'SHA256') { throw }; $rejected = $true }
    Assert-Release $rejected 'Changed locked sensor DLL was accepted.'
    Write-Output 'PASS Sensor lock: unlisted input excluded and changed locked DLL rejected.'
}

Test-PortableRelease
Test-SensorLock
# The fixture is unique and contains only this run's generated/copy inputs.
$checked = [IO.Path]::GetFullPath($fixture)
if ([IO.Path]::GetDirectoryName($checked) -eq $outputRoot -and [IO.Path]::GetFileName($checked) -eq $runName) {
    Remove-Item -LiteralPath $checked -Recurse -Force
}
