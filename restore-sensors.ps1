param(
    [switch]$Offline,
    [switch]$VerifyOnly
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
Add-Type -AssemblyName System.IO.Compression.FileSystem
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$vendorRoot = Join-Path $PSScriptRoot 'vendor'
$lockPath = Join-Path $vendorRoot 'sensors-lock.json'
if (-not (Test-Path -LiteralPath $lockPath)) { throw 'Missing vendor/sensors-lock.json. Restore the checked-in lock file first.' }
$sensorLock = Get-Content -LiteralPath $lockPath -Raw -Encoding UTF8 | ConvertFrom-Json
$pawnIoUrl = 'https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe'
$pawnIoHash = '1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032'
if ($sensorLock.schemaVersion -ne 1 -or $sensorLock.target -ne 'net472/win-x64') { throw 'Unsupported sensor dependency lock.' }

function Assert-Hash([string]$Path, [string]$ExpectedHash) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Missing locked file: $Path" }
    $actualHash = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actualHash -ne $ExpectedHash.ToLowerInvariant()) { throw "SHA256 mismatch: $Path. Remove this file and restore from the locked source; no unverified data was used." }
}

function Restore-Download([string]$Url, [string]$Path, [string]$ExpectedHash) {
    if (Test-Path -LiteralPath $Path -PathType Leaf) { Assert-Hash $Path $ExpectedHash; return }
    if ($Offline -or $VerifyOnly) { throw "Missing cached file: $Path. Run restore-sensors.ps1 online first." }
    $uri = [Uri]$Url
    $isPinnedInstaller = $Url -ceq $pawnIoUrl -and $ExpectedHash -eq $pawnIoHash
    if ($uri.Scheme -ne 'https' -or ($uri.Host -notin @('api.nuget.org', 'raw.githubusercontent.com') -and !$isPinnedInstaller)) { throw "Unapproved dependency download origin: $Url" }
    $partialPath = $Path + '.partial'
    try {
        Invoke-WebRequest -Uri $Url -OutFile $partialPath -UseBasicParsing -TimeoutSec 120
        Assert-Hash $partialPath $ExpectedHash
        Move-Item -LiteralPath $partialPath -Destination $Path -Force
    }
    finally { if (Test-Path -LiteralPath $partialPath) { Remove-Item -LiteralPath $partialPath -Force } }
}

function Restore-ZipEntry($Zip, [string]$EntryPath, [string]$Destination, [string]$ExpectedHash) {
    if (Test-Path -LiteralPath $Destination -PathType Leaf) {
        $actualHash = (Get-FileHash -LiteralPath $Destination -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actualHash -eq $ExpectedHash) { return }
        if ($VerifyOnly) { throw "SHA256 mismatch: $Destination" }
    }
    elseif ($VerifyOnly) { throw "Missing runtime or notice file: $Destination" }
    $entry = $Zip.GetEntry($EntryPath)
    if ($null -eq $entry) { throw "Missing locked package entry: $EntryPath" }
    $partialPath = $Destination + '.partial'
    try {
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $partialPath, $true)
        Assert-Hash $partialPath $ExpectedHash
        Move-Item -LiteralPath $partialPath -Destination $Destination -Force
    }
    finally { if (Test-Path -LiteralPath $partialPath) { Remove-Item -LiteralPath $partialPath -Force } }
}

foreach ($directory in @('packages', 'runtime', 'licenses', 'hardware')) {
    $directoryPath = Join-Path $vendorRoot $directory
    if (-not $VerifyOnly) { New-Item -ItemType Directory -Force -Path $directoryPath | Out-Null }
}

foreach ($package in $sensorLock.packages) {
    $normalizedId = $package.id.ToLowerInvariant()
    $expectedUrl = "https://api.nuget.org/v3-flatcontainer/$normalizedId/$($package.version)/$normalizedId.$($package.version).nupkg"
    if ($normalizedId -notmatch '^[a-z0-9.-]+$' -or $package.version -notmatch '^\d+\.\d+\.\d+$' -or $package.url -ne $expectedUrl) { throw "Invalid pinned NuGet identity: $($package.id)" }
    $packagePath = Join-Path $vendorRoot "packages/$normalizedId.$($package.version).nupkg"
    Restore-Download $package.url $packagePath $package.sha256
    $zip = [IO.Compression.ZipFile]::OpenRead($packagePath)
    try {
        foreach ($asset in $package.runtimeAssets) {
            if ($asset.file -ne [IO.Path]::GetFileName($asset.file) -or $asset.file -notlike '*.dll' -or $asset.entry -like 'ref/*') { throw 'Invalid runtime asset entry.' }
            Restore-ZipEntry $zip $asset.entry (Join-Path $vendorRoot "runtime/$($asset.file)") $asset.sha256
        }
        foreach ($notice in $package.packageNotices) {
            if ($notice.file -ne [IO.Path]::GetFileName($notice.file)) { throw 'Invalid package notice path.' }
            Restore-ZipEntry $zip $notice.entry (Join-Path $vendorRoot "licenses/$($notice.file)") $notice.sha256
        }
    }
    finally { $zip.Dispose() }
}

foreach ($notice in $sensorLock.upstreamNotices) {
    if ($notice.file -ne [IO.Path]::GetFileName($notice.file)) { throw 'Invalid upstream notice path.' }
    Restore-Download $notice.url (Join-Path $vendorRoot "licenses/$($notice.file)") $notice.sha256
}

# Packaging requires the verified installer file. Never launch it during restore.
Restore-Download $pawnIoUrl (Join-Path $vendorRoot 'hardware/PawnIO_setup.exe') $pawnIoHash

$expectedDlls = @($sensorLock.packages | ForEach-Object { $_.runtimeAssets } | ForEach-Object { $_.file })
foreach ($runtimeDll in Get-ChildItem -LiteralPath (Join-Path $vendorRoot 'runtime') -Filter '*.dll') {
    if ($runtimeDll.Name -notin $expectedDlls) { throw "Unexpected DLL in vendor/runtime: $($runtimeDll.Name). Review and remove it before packaging." }
}
$runtimeBytes = ($sensorLock.packages | ForEach-Object { $_.runtimeAssets } | Measure-Object -Property length -Sum).Sum
Write-Host ("Sensor dependencies verified: {0} pinned packages, {1} runtime DLLs, {2:N2} MiB (net472/win-x64)." -f $sensorLock.packages.Count, $expectedDlls.Count, ($runtimeBytes / 1MB))
Write-Host 'System.Management uses the Windows .NET Framework assembly. No installer, service, executable, or driver was run.'
