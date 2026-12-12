param(
    [string]$Filter = '',
    [switch]$Debug
)
$ErrorActionPreference = 'Stop'
$dotnet = Join-Path $PSScriptRoot '.tools/dotnet/dotnet.exe'
if (!(Test-Path -LiteralPath $dotnet)) { throw 'Run pnpm test:setup from the repository root to install the local .NET SDK; see the root README.md.' }
$configuration = if ($Debug) { 'Debug' } else { 'Release' }
$buildCommand = 'pnpm build:application' + $(if ($Debug) { ' -Debug' } else { '' })
foreach ($output in @("app/$configuration/strand-production.exe", "app/$configuration/strand-observed.exe", "bin/$configuration/net10.0-windows/Strand.ApplicationTests.dll")) {
    if (!(Test-Path -LiteralPath (Join-Path $PSScriptRoot $output))) { throw "Missing $configuration build output: $output. Run $buildCommand first." }
}
$env:DOTNET_ROOT = Split-Path $dotnet
$env:DOTNET_CLI_HOME = Join-Path $PSScriptRoot '.tools/cli'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:NUGET_PACKAGES = Join-Path $PSScriptRoot '.packages'
$env:STRAND_TEST_ROOT = $PSScriptRoot
$env:STRAND_TEST_CONFIGURATION = $configuration
Push-Location $PSScriptRoot
try {
    $env:STRAND_TEST_RUN = [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff') + '-' + $configuration
    $output = Join-Path $PSScriptRoot ('artifacts/' + $env:STRAND_TEST_RUN)
    New-Item -ItemType Directory -Force -Path $output | Out-Null
    $arguments = @('test', '--configuration', $configuration, '--no-build', '--no-restore', '--nologo', '--results-directory', $output,
        '--logger', 'trx;LogFileName=results.trx', '--logger', 'console;verbosity=normal')
    if ($Filter) { $arguments += @('--filter', $Filter) }
    $timer = [Diagnostics.Stopwatch]::StartNew()
    & $dotnet @arguments
    $code = $LASTEXITCODE
    [ordered]@{ configuration = $configuration; seconds = $timer.Elapsed.TotalSeconds; exitCode = $code } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $output 'wall-time.json')
    $cleanup = Join-Path $output 'cleanup.json'
    if (!(Test-Path -LiteralPath $cleanup)) { throw "Cleanup report missing: $output" }
    $result = Get-Content -LiteralPath $cleanup -Raw | ConvertFrom-Json
    if ($result.error -or !$result.tempRemoved -or !$result.processesExited -or !$result.portClosed) { throw "Cleanup failed: $cleanup" }
    if ($code -ne 0) { throw "Application tests failed; see $output" }
} finally { Pop-Location }
