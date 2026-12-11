param(
    [ValidateRange(1, 1000)][int]$Runs = 1,
    [ValidateSet('reuse', 'fresh')][string]$Lifetime = 'reuse',
    [string]$Filter = '',
    [switch]$FailureProbe,
    [switch]$NoBuild
)
$ErrorActionPreference = 'Stop'
$dotnet = Join-Path $PSScriptRoot '.tools/dotnet/dotnet.exe'
if (!(Test-Path -LiteralPath $dotnet)) { throw 'Install an x64 .NET 10 SDK under .tools/dotnet, as described in README.md.' }
if (!(Test-Path -LiteralPath (Join-Path $PSScriptRoot 'app/strand.exe'))) { throw 'Run build-app.ps1 first.' }
$env:DOTNET_ROOT = Split-Path $dotnet
$env:DOTNET_CLI_HOME = Join-Path $PSScriptRoot '.tools/cli'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:NUGET_PACKAGES = Join-Path $PSScriptRoot '.packages'
$env:STRAND_POC_ROOT = $PSScriptRoot
$env:STRAND_POC_LIFETIME = $Lifetime
$env:STRAND_POC_FAIL_AFTER_NATIVE_OPEN = if ($FailureProbe) { '1' } else { '' }
if ($FailureProbe) { $Filter = 'TestCategory=hybrid' }
Push-Location $PSScriptRoot
try {
    if (!$NoBuild) {
        & $dotnet build --nologo
        if ($LASTEXITCODE -ne 0) { throw 'POC build failed' }
    }
    for ($run = 1; $run -le $Runs; $run++) {
        $env:STRAND_POC_RUN = [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff') + '-' + $Lifetime
        $output = Join-Path $PSScriptRoot ('artifacts/' + $env:STRAND_POC_RUN)
        New-Item -ItemType Directory -Force -Path $output | Out-Null
        $arguments = @('test', '--no-build', '--no-restore', '--nologo', '--results-directory', $output,
            '--logger', 'trx;LogFileName=results.trx', '--logger', 'console;verbosity=normal')
        if ($Filter) { $arguments += @('--filter', $Filter) }
        $timer = [Diagnostics.Stopwatch]::StartNew()
        & $dotnet @arguments
        $code = $LASTEXITCODE
        [ordered]@{ seconds = $timer.Elapsed.TotalSeconds; exitCode = $code; lifetime = $Lifetime; failureProbe = [bool]$FailureProbe } |
            ConvertTo-Json | Set-Content -LiteralPath (Join-Path $output 'wall-time.json')
        $cleanup = Join-Path $output 'cleanup.json'
        if (!(Test-Path -LiteralPath $cleanup)) { throw "Cleanup report missing: $output" }
        $result = Get-Content -LiteralPath $cleanup -Raw | ConvertFrom-Json
        if ($result.error -or !$result.tempRemoved -or !$result.processesExited -or !$result.portClosed) { throw "Cleanup failed: $cleanup" }
        if ($code -ne 0 -and !$FailureProbe) { throw "Run $run failed; see $output" }
        if ($FailureProbe) {
            if ($code -eq 0) { throw 'The deliberate failure probe unexpectedly passed' }
            $trx = Get-Content -LiteralPath (Join-Path $output 'results.trx') -Raw
            if (!$trx.Contains('Deliberate cleanup probe after opening native Save As')) { throw 'The failure probe failed for an unexpected reason' }
        }
    }
} finally { Pop-Location }
