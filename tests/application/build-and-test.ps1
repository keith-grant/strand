param(
    [string]$Filter = '',
    [switch]$Debug
)
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'build.ps1') -Debug:$Debug
& (Join-Path $PSScriptRoot 'run.ps1') -Debug:$Debug -Filter $Filter
