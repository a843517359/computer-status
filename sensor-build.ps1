function Copy-SensorRuntime {
    param([string]$TaskRoot, [string]$OutputDirectory, [string]$ExecutableName)
    $sensorRuntime = Join-Path $TaskRoot 'vendor\runtime'
    if (-not (Test-Path -LiteralPath (Join-Path $sensorRuntime 'LibreHardwareMonitorLib.dll'))) { throw '缺少内置传感器库，请先运行 restore-sensors.ps1。' }
    $sensorDestination = Join-Path $OutputDirectory 'sensors'
    New-Item -ItemType Directory -Force -Path $sensorDestination | Out-Null
    $sensorLock = Get-Content -LiteralPath (Join-Path $TaskRoot 'vendor\sensors-lock.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $assets = @($sensorLock.packages | ForEach-Object { $_.runtimeAssets } | Where-Object { $_ })
    $notices = @($sensorLock.packages | ForEach-Object { $_.packageNotices } | Where-Object { $_ }) + @($sensorLock.upstreamNotices)
    function Copy-LockedFile($Asset, [string]$SourceDirectory, [string]$TargetDirectory) {
        if ($Asset.file -ne [IO.Path]::GetFileName($Asset.file)) { throw "Invalid locked file name: $($Asset.file)" }
        $source = Join-Path $SourceDirectory $Asset.file
        if ((Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne $Asset.sha256) { throw "SHA256 mismatch: $source" }
        [IO.Directory]::CreateDirectory($TargetDirectory) | Out-Null
        Copy-Item -LiteralPath $source -Destination $TargetDirectory -Force
    }
    foreach ($asset in $assets) { Copy-LockedFile $asset $sensorRuntime $sensorDestination }
    $vendor = Join-Path $TaskRoot 'vendor'
    $licenseOutput = Join-Path $OutputDirectory 'licenses'
    foreach ($notice in $notices) { Copy-LockedFile $notice (Join-Path $vendor 'licenses') $licenseOutput }
    Copy-Item -LiteralPath (Join-Path $vendor 'licenses\README.md') -Destination $licenseOutput -Force
    $driver = @{ file='PawnIO_setup.exe'; sha256='1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032' }
    Copy-LockedFile $driver (Join-Path $vendor 'hardware') (Join-Path $OutputDirectory 'hardware')
    foreach ($sensorManifest in @('sensors-lock.json', 'PawnIO-NOTICE.txt')) {
        $sensorManifestPath = Join-Path $TaskRoot ('vendor\' + $sensorManifest)
        Copy-Item -LiteralPath $sensorManifestPath -Destination $OutputDirectory -Force
    }
    $redirects = New-Object System.Collections.Generic.List[string]
    foreach ($asset in $assets) {
        $sensorAssembly = [System.Reflection.AssemblyName]::GetAssemblyName((Join-Path $sensorDestination $asset.file))
        $sensorToken = $sensorAssembly.GetPublicKeyToken()
        if ($sensorToken.Length -eq 0) { continue }
        $sensorTokenString = [BitConverter]::ToString($sensorToken).Replace('-', '').ToLowerInvariant()
        $redirects.Add('<dependentAssembly><assemblyIdentity name="' + $sensorAssembly.Name + '" publicKeyToken="' + $sensorTokenString + '" culture="neutral"/><bindingRedirect oldVersion="0.0.0.0-' + $sensorAssembly.Version + '" newVersion="' + $sensorAssembly.Version + '"/></dependentAssembly>')
    }
    $sensorConfig = '<?xml version="1.0" encoding="utf-8"?><configuration><startup useLegacyV2RuntimeActivationPolicy="true"><supportedRuntime version="v4.0" sku=".NETFramework,Version=v4.8"/></startup><runtime><assemblyBinding xmlns="urn:schemas-microsoft-com:asm.v1"><probing privatePath="sensors"/>' + ($redirects -join '') + '</assemblyBinding></runtime></configuration>'
    [System.IO.File]::WriteAllText((Join-Path $OutputDirectory ($ExecutableName + '.config')), $sensorConfig, [System.Text.UTF8Encoding]::new($false))
}
