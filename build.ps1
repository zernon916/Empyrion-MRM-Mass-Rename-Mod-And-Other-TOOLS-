param(
    [string]$ManagedDir = "C:\Program Files (x86)\Steam\steamapps\common\Empyrion - Galactic Survival\Client\Empyrion_Data\Managed"
)
$ErrorActionPreference = "Stop"
$sdkLines = dotnet --list-sdks
$sdk = $sdkLines | ForEach-Object {
    if ($_ -match '^([^ ]+) \[(.+)\]$') { Join-Path (Join-Path $Matches[2] $Matches[1]) "Roslyn\bincore\csc.dll" }
} | Where-Object { Test-Path $_ } | Select-Object -Last 1
if (!$sdk) { throw "Install a .NET SDK with Roslyn." }
$refs = @("mscorlib.dll", "System.dll", "System.Core.dll", "netstandard.dll", "ModApi.dll", "UnityEngine.CoreModule.dll", "UnityEngine.dll") |
    Where-Object { Test-Path (Join-Path $ManagedDir $_) } |
    ForEach-Object { "/reference:" + (Join-Path $ManagedDir $_) }
if (!(Test-Path (Join-Path $ManagedDir "ModApi.dll"))) { throw "ModApi.dll not found. Supply -ManagedDir." }
Push-Location $PSScriptRoot
try {
    New-Item -ItemType Directory -Force build | Out-Null
    & dotnet $sdk /nologo /target:library /nostdlib+ /optimize+ /resource:MassRename.html,ScriptRename.MassRename.html /out:build\ScriptRename.dll $refs ScriptRename.cs WebRename.cs
    if ($LASTEXITCODE -ne 0) { throw "Compilation failed." }
    @"
Name: ScriptRename
Description: "Mass Rename with in-game viewer and ship ID naming tag."
Author: Luke / Freebuff
Version: 1.7
ModTargets: Client
"@ | Set-Content build\ScriptRename_Info.yaml -Encoding utf8
    Write-Host "Built build\ScriptRename.dll"
} finally { Pop-Location }
