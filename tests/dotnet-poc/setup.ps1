$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$tools = Join-Path $PSScriptRoot '.tools'
$sdk = Join-Path $tools 'dotnet'
if (Test-Path -LiteralPath (Join-Path $sdk 'dotnet.exe')) {
    & (Join-Path $sdk 'dotnet.exe') --version
    exit $LASTEXITCODE
}
Write-Host 'Setup: downloading the official x64 .NET SDK 10.0.405 into .tools/dotnet.'
Write-Host 'No system PATH change, workload installation or Playwright browser download is needed.'
New-Item -ItemType Directory -Force -Path $tools | Out-Null
$archive = Join-Path $tools 'sdk.zip'
Invoke-WebRequest -UseBasicParsing -Uri 'https://builds.dotnet.microsoft.com/dotnet/Sdk/10.0.405/dotnet-sdk-10.0.405-win-x64.zip' -OutFile $archive
$expected = '0f6f74b00a3a610520f722ae54ef00fdd5039df797eae23f42ed705a0d7d156759ca4aedbf888f5039d60d75e9a547e330e03e3f73a567a06c519fb09237c282'
if ((Get-FileHash -LiteralPath $archive -Algorithm SHA512).Hash -ne $expected) { throw 'SDK SHA512 mismatch' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::ExtractToDirectory($archive, $sdk)
Remove-Item -LiteralPath $archive
$env:DOTNET_CLI_HOME = Join-Path $tools 'cli'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
& (Join-Path $sdk 'dotnet.exe') --info
