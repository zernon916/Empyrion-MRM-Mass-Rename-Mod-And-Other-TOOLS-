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
Push-Location $PSScriptRoot
try {
    New-Item -ItemType Directory -Force build | Out-Null
    & dotnet $sdk /nologo /target:library /nostdlib+ /optimize+ /out:build\RenameApi.dll $refs RenameApi.cs
    if ($LASTEXITCODE -ne 0) { throw "RenameApi compilation failed." }
    & dotnet $sdk /nologo /target:library /nostdlib+ /optimize+ /out:build\ScriptRename.dll /reference:build\RenameApi.dll $refs ServerRename.cs ..\RenamePackets.cs
    if ($LASTEXITCODE -ne 0) { throw "Compilation failed." }
    Copy-Item ScriptRename_Info.yaml build\ScriptRename_Info.yaml -Force
    Write-Host "Built server\build\ScriptRename.dll"
} finally { Pop-Location }
