function Copy-SmartRuntime {
    param([string]$TaskRoot, [string]$OutputDirectory)
    $taskSmartRoot = Join-Path $TaskRoot 'vendor\smartmontools'
    $taskLockPath = Join-Path $TaskRoot 'vendor\smartmontools-lock.json'
    if (-not (Test-Path -LiteralPath $taskLockPath)) { throw 'Missing smartmontools-lock.json; run restore-smartmontools.ps1.' }
    $taskLock = Get-Content -LiteralPath $taskLockPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $taskDestination = Join-Path $OutputDirectory 'tools\smartmontools'
    foreach ($taskFile in $taskLock.files) {
        $taskSourceFile = Join-Path $taskSmartRoot $taskFile.path
        if (-not (Test-Path -LiteralPath $taskSourceFile -PathType Leaf) -or (Get-FileHash -LiteralPath $taskSourceFile -Algorithm SHA256).Hash.ToLowerInvariant() -ne $taskFile.sha256) {
            throw ('Missing or changed smartmontools component: ' + $taskFile.path + '. Run restore-smartmontools.ps1.')
        }
        $taskTargetFile = Join-Path $taskDestination $taskFile.path
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($taskTargetFile)) | Out-Null
        Copy-Item -LiteralPath $taskSourceFile -Destination $taskTargetFile -Force
    }
    Copy-Item -LiteralPath $taskLockPath -Destination $OutputDirectory -Force
}
