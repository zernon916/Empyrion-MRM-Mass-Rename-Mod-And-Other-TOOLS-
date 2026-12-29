param(
    [Parameter(Mandatory=$true)]
    [string]$ManagedDir
)
$ErrorActionPreference = "Stop"
$sdk = dotnet --list-sdks | ForEach-Object {
    if ($_ -match '^([^ ]+) \[(.+)\]$') { Join-Path (Join-Path $Matches[2] $Matches[1]) "Roslyn\bincore\csc.dll" }
} | Where-Object { Test-Path $_ } | Select-Object -Last 1
if (!$sdk) { throw "Install a .NET SDK with Roslyn." }
if (!(Test-Path (Join-Path $ManagedDir "ModApi.dll"))) { throw "ModApi.dll not found." }
$refs = @("mscorlib.dll","System.dll","System.Core.dll","netstandard.dll","ModApi.dll","UnityEngine.CoreModule.dll","UnityEngine.dll") |
    Where-Object { Test-Path (Join-Path $ManagedDir $_) } |
    ForEach-Object { "/reference:" + (Join-Path $ManagedDir $_) }
Push-Location (Join-Path $PSScriptRoot "..")
try {
    New-Item -ItemType Directory -Force server\build\client | Out-Null
    & dotnet $sdk /nologo /target:library /nostdlib+ /optimize+ /resource:MassRename.html,ScriptRename.MassRename.html /out:server\build\client\ScriptRename.dll $refs ScriptRename.cs WebRename.cs RenamePackets.cs MultiplayerRename.cs NativeDeviceNames.cs server\RenameApi.cs
    if ($LASTEXITCODE -ne 0) { throw "Client compilation failed." }
    @"
Name: ScriptRename
Description: "Mass Rename multiplayer viewer preview."
Author: Luke / Freebuff
Version: 1.12-native-update-preview
ModTargets: Client
"@ | Set-Content server\build\client\ScriptRename_Info.yaml -Encoding utf8
} finally { Pop-Location }
