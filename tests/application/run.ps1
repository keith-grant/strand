param(
    [ValidateRange(1, 1000)][int]$Runs = 1,
    [ValidateSet('reuse', 'fresh')][string]$Lifetime = 'reuse',
    [string]$Filter = '',
    [switch]$FailureProbe,
    [switch]$NoBuild,
    [switch]$NoAppBuild,
    [switch]$Debug
)
$ErrorActionPreference = 'Stop'
$dotnet = Join-Path $PSScriptRoot '.tools/dotnet/dotnet.exe'
if (!(Test-Path -LiteralPath $dotnet)) { throw 'Run pnpm test:setup from the repository root to install the local .NET SDK; see the root README.md.' }
$configuration = if ($Debug) { 'Debug' } else { 'Release' }
if (!$NoAppBuild) { & (Join-Path $PSScriptRoot 'build-app.ps1') -Debug:$Debug }
foreach ($variant in @('production', 'observed')) {
    if (!(Test-Path -LiteralPath (Join-Path $PSScriptRoot "app/$configuration/strand-$variant.exe"))) { throw "Build the $configuration application first, or omit -NoAppBuild." }
}
$env:DOTNET_ROOT = Split-Path $dotnet
$env:DOTNET_CLI_HOME = Join-Path $PSScriptRoot '.tools/cli'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:NUGET_PACKAGES = Join-Path $PSScriptRoot '.packages'
$env:STRAND_TEST_ROOT = $PSScriptRoot
$env:STRAND_TEST_CONFIGURATION = $configuration
$env:STRAND_TEST_LIFETIME = $Lifetime
$env:STRAND_TEST_FAIL_AFTER_NATIVE_OPEN = if ($FailureProbe) { '1' } else { '' }
if ($FailureProbe) { $Filter = 'TestCategory=hybrid' }
Push-Location $PSScriptRoot
try {
    if (!$NoBuild) {
        & $dotnet restore --locked-mode --nologo
        if ($LASTEXITCODE -ne 0) { throw 'Locked package restore failed' }
        & $dotnet build --configuration $configuration --no-restore --nologo
        if ($LASTEXITCODE -ne 0) { throw 'Application tests build failed' }
    }
    $failedRuns = 0
    for ($run = 1; $run -le $Runs; $run++) {
        $env:STRAND_TEST_RUN = [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff') + '-' + $configuration + '-' + $Lifetime
        $output = Join-Path $PSScriptRoot ('artifacts/' + $env:STRAND_TEST_RUN)
        New-Item -ItemType Directory -Force -Path $output | Out-Null
        $arguments = @('test', '--configuration', $configuration, '--no-build', '--no-restore', '--nologo', '--results-directory', $output,
            '--logger', 'trx;LogFileName=results.trx', '--logger', 'console;verbosity=normal')
        if ($Filter) { $arguments += @('--filter', $Filter) }
        $timer = [Diagnostics.Stopwatch]::StartNew()
        & $dotnet @arguments
        $code = $LASTEXITCODE
        [ordered]@{ configuration = $configuration; seconds = $timer.Elapsed.TotalSeconds; exitCode = $code; lifetime = $Lifetime; failureProbe = [bool]$FailureProbe } |
            ConvertTo-Json | Set-Content -LiteralPath (Join-Path $output 'wall-time.json')
        $cleanup = Join-Path $output 'cleanup.json'
        if (!(Test-Path -LiteralPath $cleanup)) { throw "Cleanup report missing: $output" }
        $result = Get-Content -LiteralPath $cleanup -Raw | ConvertFrom-Json
        if ($result.error -or !$result.tempRemoved -or !$result.processesExited -or !$result.portClosed) { throw "Cleanup failed: $cleanup" }
        if ($code -ne 0 -and !$FailureProbe) { $failedRuns++; Write-Warning "Run $run failed; see $output" }
        if ($FailureProbe) {
            if ($code -eq 0) { throw 'The deliberate failure probe unexpectedly passed' }
            $trx = Get-Content -LiteralPath (Join-Path $output 'results.trx') -Raw
            if (!$trx.Contains('Deliberate cleanup probe after opening native Save As')) { throw 'The failure probe failed for an unexpected reason' }
        }
    }
    if ($failedRuns -gt 0) { throw "$failedRuns of $Runs application test runs failed" }
} finally { Pop-Location }
