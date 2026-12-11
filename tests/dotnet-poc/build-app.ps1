$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$appDir = Join-Path $PSScriptRoot 'app'
New-Item -ItemType Directory -Force -Path $appDir | Out-Null
$overlay = Join-Path $appDir 'tauri.poc.json'
# Keep the production frontend and all existing window settings. Port zero asks Chromium
# to allocate a free port and publish it in the isolated profile's DevToolsActivePort file.
$config = Get-Content -LiteralPath (Join-Path $repo 'src-tauri/tauri.conf.json') -Raw | ConvertFrom-Json
foreach ($window in $config.app.windows) {
    $window | Add-Member -NotePropertyName additionalBrowserArgs -NotePropertyValue '--disable-features=msWebOOUI,msPdfOOUI,msSmartScreenProtection --remote-debugging-address=127.0.0.1 --remote-debugging-port=0' -Force
}
@{ identifier = 'org.strand.writer.dotnetpoc'; app = @{ windows = @($config.app.windows) } } | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $overlay -Encoding UTF8
Push-Location $repo
$previousTarget = $env:CARGO_TARGET_DIR
try {
    # Reuse the ordinary Cargo compilation cache, then keep our executable separately.
    $env:CARGO_TARGET_DIR = Join-Path $repo 'src-tauri/target'
    $timer = [Diagnostics.Stopwatch]::StartNew()
    & pnpm tauri build --debug --config $overlay
    if ($LASTEXITCODE -ne 0) { throw 'Strand build failed' }
    Copy-Item -LiteralPath (Join-Path $env:CARGO_TARGET_DIR 'debug/strand.exe') -Destination (Join-Path $appDir 'strand.exe')
    [ordered]@{ elapsedSeconds = $timer.Elapsed.TotalSeconds; commit = (& git rev-parse HEAD); builtUtc = [DateTime]::UtcNow.ToString('o') } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $appDir 'build.json')
} finally {
    $env:CARGO_TARGET_DIR = $previousTarget
    Pop-Location
}
