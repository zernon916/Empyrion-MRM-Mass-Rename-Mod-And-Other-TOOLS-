param([Parameter(Mandatory=$true)][string]$ManagedDir)
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'server\build-client-preview.ps1') -ManagedDir $ManagedDir
