param([string]$OutputDirectory = '')
$ErrorActionPreference = 'Stop'
$taskRoot = [System.IO.Path]::GetFullPath($PSScriptRoot)
$taskOutput = if ($OutputDirectory) { [System.IO.Path]::GetFullPath($OutputDirectory) } else { Join-Path $taskRoot 'dist\release-build' }
$stageName = '.package-' + [Guid]::NewGuid().ToString('N')
$stage = [IO.Path]::GetFullPath((Join-Path $taskOutput $stageName))
$payload = Join-Path $stage 'payload'
$archiveName = 'QingMonitor-1.9.0-win-x64.zip'
$stagedZip = Join-Path $stage $archiveName
$dist = Join-Path $taskRoot 'dist'

function Publish-Archive([string]$File, [string]$Directory) {
    [IO.Directory]::CreateDirectory($Directory) | Out-Null
    $destination = Join-Path $Directory $archiveName
    $temp = Join-Path $Directory ($stageName + '.zip.tmp')
    try {
        [IO.File]::Copy($File, $temp)
        if ([IO.File]::Exists($destination)) { [IO.File]::Replace($temp, $destination, [NullString]::Value) }
        else { [IO.File]::Move($temp, $destination) }
    } finally { if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) } }
}

try {
    & (Join-Path $taskRoot 'build.ps1') -OutputDirectory $payload
    foreach ($name in 'QingMonitor.exe','QingMonitor.exe.config','README.md','RESEARCH.md','LICENSE','VALIDATION.md','THIRD_PARTY_NOTICES.md','PawnIO-NOTICE.txt','sensors-lock.json','smartmontools-lock.json') {
        if (-not [IO.File]::Exists((Join-Path $payload $name))) { throw "发行文件缺失：$name" }
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($payload, $stagedZip)
    $files = @(Get-ChildItem -LiteralPath $payload -Recurse -File)
    $expected = @{}
    foreach ($file in $files) {
        $relative = $file.FullName.Substring($payload.Length + 1).Replace('\','/')
        $expected[$relative] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    }
    $zip = [IO.Compression.ZipFile]::OpenRead($stagedZip)
    $hash = [Security.Cryptography.SHA256]::Create()
    try {
        foreach ($entry in $zip.Entries) {
            $name = $entry.FullName.Replace('\','/')
            if ($name.EndsWith('/')) { continue }
            $stream = $entry.Open()
            try { $actual = [BitConverter]::ToString($hash.ComputeHash($stream)).Replace('-','') } finally { $stream.Dispose() }
            if ($expected[$name] -ne $actual) { throw "发行包存在多余或不一致的文件：$name" }
            $expected.Remove($name)
        }
        if ($expected.Count) { throw '发行包缺少已构建的文件。' }
    } finally { $hash.Dispose(); $zip.Dispose() }
    # Keep the existing build output contract while packaging only the clean stage.
    foreach ($file in $files) {
        $target = Join-Path $taskOutput $file.FullName.Substring($payload.Length + 1)
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
        Copy-Item -LiteralPath $file.FullName -Destination $target -Force
    }
    Publish-Archive $stagedZip $taskOutput
    if ($taskOutput.TrimEnd('\') -ne $dist.TrimEnd('\')) { Publish-Archive $stagedZip $dist }
    $archive = Join-Path $dist $archiveName
    Write-Host ('完整包已生成：' + $archive)
    & (Join-Path $taskRoot 'unpack-latest.ps1') -ArchivePath $archive
} finally {
    if ([IO.Path]::GetDirectoryName($stage) -eq $taskOutput.TrimEnd('\') -and [IO.Path]::GetFileName($stage) -eq $stageName -and [IO.Directory]::Exists($stage)) {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
