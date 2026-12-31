#Requires -Version 5.1
<#
.SYNOPSIS
Test and build ftd-explosion-realism against the local From the Depths installation, and optionally install it.
.EXAMPLE
./Build.ps1 -Install
.EXAMPLE
./Build.ps1 -GamePath 'D:\SteamLibrary\steamapps\common\From The Depths' -Dotnet 'C:\sdk\dotnet.exe'
#>
[CmdletBinding()]
param(
    [string] $GamePath,
    [string] $Dotnet,
    [switch] $Install,
    [switch] $SkipTests,
    [switch] $OnCard # run the tests on the graphics card as well. By default they use the processor and leave the card alone
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

# .game-path and .dotnet-path are optional one-line files for machine-specific locations. Git ignores them.
function Read-LocalPath([string] $Name) {
    $file = Join-Path $root $Name
    if (Test-Path -LiteralPath $file) { (Get-Content -LiteralPath $file -TotalCount 1).Trim() }
}
if (!$GamePath) { $GamePath = Read-LocalPath '.game-path' }
if (!$GamePath) {
    $steam = (Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath
    if ($steam) {
        $libraries = Select-String -LiteralPath (Join-Path $steam 'steamapps\libraryfolders.vdf') -Pattern '"path"\s+"(.+)"' |
            ForEach-Object { $_.Matches[0].Groups[1].Value.Replace('\\', '\') }
        $GamePath = $libraries | ForEach-Object { Join-Path $_ 'steamapps\common\From The Depths' } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    }
}
$managed = if ($GamePath) { Join-Path $GamePath 'From_The_Depths_Data\Managed' }
if (!$managed -or !(Test-Path -LiteralPath (Join-Path $managed 'Ftd.dll'))) { throw 'From the Depths was not found. Pass -GamePath.' }
if (!$Dotnet) { $Dotnet = Read-LocalPath '.dotnet-path' }
if (!$Dotnet) { $Dotnet = 'dotnet' }
if (!(& $Dotnet --list-sdks)) { throw "No .NET SDK at '$Dotnet'. Install the .NET 10 SDK or pass -Dotnet." }

$compiler = Join-Path $root 'tools\ShaderCompiler\bin\Release\net10.0\ShaderCompiler.dll'
& $Dotnet build (Join-Path $root 'tools\ShaderCompiler\ShaderCompiler.csproj') -c Release -v q -nologo | Where-Object { $_ -match 'error' }
if ($LASTEXITCODE) { throw 'The shader compiler did not compile.' }
& $Dotnet $compiler (Join-Path $root 'src\Shaders') (Join-Path $root 'build\shaders') | Where-Object { $_ -notmatch 'warning X' }
if ($LASTEXITCODE) { throw 'The shaders did not compile.' }

if (!$SkipTests -and (Test-Path -LiteralPath (Join-Path $root 'tests\Tests.csproj'))) {
    & $Dotnet build (Join-Path $root 'tests\Tests.csproj') -c Release -v q -nologo
    if ($LASTEXITCODE) { throw 'The tests did not compile.' }
    foreach ($where in @('cpu') + @(if ($OnCard) { 'gpu' })) {
        & $Dotnet (Join-Path $root 'tests\bin\Release\net10.0\Tests.dll') (Join-Path $root 'build\shaders') $where
        if ($LASTEXITCODE) { throw "Tests failed ($where)." }
    }
}
& $Dotnet build (Join-Path $root 'src\FtdExplosionRealism.csproj') -c Release -v q -nologo "-p:GameManagedDir=$($managed.Replace('\', '/'))"
if ($LASTEXITCODE) { throw 'The mod did not compile.' }

$out = Join-Path $root 'build\ftd-explosion-realism'
$null = New-Item -ItemType Directory -Force -Path $out
Copy-Item -LiteralPath (Join-Path $root 'src\bin\Release\netstandard2.1\FtdExplosionRealism.dll'), (Join-Path $root 'mod\plugin.json'), (Join-Path $root 'mod\header.header') -Destination $out
Write-Host "Built $out"

if ($Install) {
    if (Get-Process -Name 'From_The_Depths' -ErrorAction SilentlyContinue) { throw 'Close From the Depths first. It locks the DLL.' }
    # Since 4.4.5 the player folder is in LocalLow. SaveLocation.txt beside the game can move it.
    $redirect = Join-Path $GamePath 'SaveLocation.txt'
    $player = if (Test-Path -LiteralPath $redirect) { Join-Path (Get-Content -LiteralPath $redirect -TotalCount 1).Trim() 'From The Depths' }
              else { Join-Path $env:USERPROFILE 'AppData\LocalLow\Brilliant Skies\From_The_Depths' }
    $target = Join-Path $player 'Mods\ftd-explosion-realism'
    $null = New-Item -ItemType Directory -Force -Path $target
    Copy-Item -Path (Join-Path $out '*') -Destination $target -Force
    Write-Host "Installed to $target"
}
