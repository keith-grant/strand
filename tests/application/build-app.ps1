param([switch]$Debug)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$configuration = if ($Debug) { 'Debug' } else { 'Release' }
$cargoProfile = $configuration.ToLowerInvariant()
$appDir = Join-Path $PSScriptRoot "app/$configuration"
New-Item -ItemType Directory -Force -Path $appDir | Out-Null
Push-Location $repo
$previousTarget = $env:CARGO_TARGET_DIR
try {
    $env:CARGO_TARGET_DIR = Join-Path $repo 'src-tauri/target'
    $timer = [Diagnostics.Stopwatch]::StartNew()
    foreach ($variant in @('production', 'observed')) {
        $config = Get-Content -LiteralPath src-tauri/tauri.conf.json -Raw | ConvertFrom-Json
        foreach ($window in $config.app.windows) {
            $window | Add-Member -NotePropertyName additionalBrowserArgs -NotePropertyValue '--disable-features=msWebOOUI,msPdfOOUI,msSmartScreenProtection --remote-debugging-address=127.0.0.1 --remote-debugging-port=0' -Force
        }
        $mode = if ($variant -eq 'production') { 'production' } else { 'application-test' }
        $overlay = Join-Path $appDir ($variant + '.json')
        @{
            identifier = ('org.strand.writer.application-tests.' + $variant)
            app = @{ windows = @($config.app.windows) }
            build = @{
                beforeBuildCommand = "pnpm exec tsc --noEmit && pnpm exec vite build --mode $mode --outDir tests/application/app/$configuration/frontend-$variant"
                frontendDist = "../tests/application/app/$configuration/frontend-$variant"
            }
        } | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $overlay -Encoding UTF8
        $arguments = @('tauri', 'build', '--config', $overlay)
        if ($Debug) { $arguments += '--debug' }
        & pnpm @arguments
        if ($LASTEXITCODE -ne 0) { throw "$variant application build failed" }
        Copy-Item -LiteralPath (Join-Path $env:CARGO_TARGET_DIR "$cargoProfile/strand.exe") -Destination (Join-Path $appDir "strand-$variant.exe")
    }
    [ordered]@{ configuration = $configuration; elapsedSeconds = $timer.Elapsed.TotalSeconds; commit = (& git rev-parse HEAD); builtUtc = [DateTime]::UtcNow.ToString('o') } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $appDir 'build.json')
} finally {
    $env:CARGO_TARGET_DIR = $previousTarget
    Pop-Location
}
