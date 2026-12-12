$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$results = @()
Push-Location $repo
try {
    foreach ($suite in @('test:unit', 'test:application', 'test:rust')) {
        $timer = [Diagnostics.Stopwatch]::StartNew()
        & pnpm $suite
        $results += [pscustomobject]@{ suite = $suite; exitCode = $LASTEXITCODE; seconds = $timer.Elapsed.TotalSeconds }
    }
    $output = Join-Path $PSScriptRoot 'application/artifacts'
    New-Item -ItemType Directory -Force -Path $output | Out-Null
    $results | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $output ('full-suite-' + [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss') + '.json'))
    $results | Format-Table -AutoSize
    if ($results | Where-Object exitCode -ne 0) { exit 1 }
} finally { Pop-Location }
