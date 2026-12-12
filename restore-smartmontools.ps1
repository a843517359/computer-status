param()
$ErrorActionPreference = 'Stop'
$taskRoot = [IO.Path]::GetFullPath($PSScriptRoot)
$taskLock = Get-Content -LiteralPath (Join-Path $taskRoot 'vendor\smartmontools-lock.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$taskVendor = Join-Path $taskRoot 'vendor\smartmontools'

function Test-SmartHash([string]$Path, [string]$Expected) {
    return (Test-Path -LiteralPath $Path -PathType Leaf) -and (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() -eq $Expected
}
function Get-SmartPinnedFile([string]$Url, [string]$Path, [string]$Hash) {
    if (Test-SmartHash $Path $Hash) { return }
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Path)) | Out-Null
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -UseBasicParsing -Uri $Url -OutFile $Path
    if (-not (Test-SmartHash $Path $Hash)) { throw ('SHA256 mismatch: ' + $Path) }
}

$taskComplete = $true
foreach ($taskFile in $taskLock.files) {
    if (-not (Test-SmartHash (Join-Path $taskVendor $taskFile.path) $taskFile.sha256)) { $taskComplete = $false; break }
}
if ($taskComplete) { Write-Output 'Pinned smartmontools runtime and corresponding source are already complete.'; return }

$taskDownloads = Join-Path $taskRoot 'vendor\downloads'
$taskInstaller = Join-Path $taskDownloads 'smartmontools-7.5.win32-setup.exe'
$taskSource = Join-Path $taskDownloads 'smartmontools-7.5.tar.gz'
Get-SmartPinnedFile $taskLock.installer.url $taskInstaller $taskLock.installer.sha256
Get-SmartPinnedFile $taskLock.source.url $taskSource $taskLock.source.sha256
if ((Get-AuthenticodeSignature -LiteralPath $taskInstaller).Status -ne 'Valid') { throw 'The official smartmontools installer signature could not be verified.' }

# Only unpack installers as archives. Never execute them, install a service,
# request elevation, or modify PATH. The extraction tools stay under build/.
$taskArchiveTools = Join-Path $taskRoot 'build\archive-tools'
$task7zr = Join-Path $taskArchiveTools '7zr.exe'
$task7zArchive = Join-Path $taskArchiveTools '7z2605-x64.exe'
Get-SmartPinnedFile 'https://github.com/ip7z/7zip/releases/download/26.05/7zr.exe' $task7zr '9bf582b894dfa665f852d7e9112b02290a1c303c2d95a21fcdc41ffcb03143b7'
Get-SmartPinnedFile 'https://github.com/ip7z/7zip/releases/download/26.05/7z2605-x64.exe' $task7zArchive 'fd99e86f57d8f429ef5ed045bf98315af962e2309b0f1ba87a147a44c71647d0'
$taskExtractor = Join-Path $taskArchiveTools '7zip'
& $task7zr x $task7zArchive ('-o' + $taskExtractor) '-y' | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Cannot unpack the archive extractor.' }
$task7z = Join-Path $taskExtractor '7z.exe'
$taskExtracted = Join-Path $taskRoot ('build\smartmontools-restore-' + [Guid]::NewGuid().ToString('N'))
$taskMembers = @('bin\smartctl.exe','bin\drivedb.h','doc\COPYING.txt','doc\AUTHORS.txt','doc\INSTALL.txt','doc\README.txt','doc\smartctl.8.html','doc\checksums64.txt')
& $task7z x $taskInstaller ('-o' + $taskExtracted) '-y' $taskMembers | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Cannot unpack smartmontools.' }
foreach ($taskMember in $taskMembers) {
    $taskTarget = Join-Path $taskVendor ([IO.Path]::GetFileName($taskMember))
    [IO.Directory]::CreateDirectory($taskVendor) | Out-Null
    Copy-Item -LiteralPath (Join-Path $taskExtracted $taskMember) -Destination $taskTarget -Force
}
[IO.Directory]::CreateDirectory((Join-Path $taskVendor 'source')) | Out-Null
Copy-Item -LiteralPath $taskSource -Destination (Join-Path $taskVendor 'source\smartmontools-7.5.tar.gz') -Force
foreach ($taskFile in $taskLock.files) {
    if (-not (Test-SmartHash (Join-Path $taskVendor $taskFile.path) $taskFile.sha256)) { throw ('Component mismatch or missing tracked project notice: ' + $taskFile.path) }
}
Write-Output 'Restored and verified smartmontools 7.5 x64 and its corresponding source. No software was installed.'
