<#
.SYNOPSIS
Sail a ship through set weather in a windowless, muted copy of the game, and save pictures and timings.
.DESCRIPTION
Uses the mod in build\ftd-water-realism, so run Build.ps1 first. The game runs against a throwaway player folder: it reads
SaveLocation.txt from its working directory. The real folder must stay untouched, because entering the designer makes
the game prune old autosaves. The script checks that at the end. The game is stopped, never asked to quit, because a
normal exit would write the throwaway profile to the Steam Cloud backup.
.EXAMPLE
./Probe.ps1 -Out C:\temp\water -Quick
#>
param(
    [Parameter(Mandatory)] [string] $Out,
    [string] $Blueprint = 'Neter\DWG\Plunderer.blueprint',
    [switch] $Quick,
    [switch] $Timing, # instead of pictures: six pairs of render times, mod on and off
    [switch] $Rooms, # instead of the usual views: from inside the hull, above and below the height of the sea
    [switch] $Holed, # with -Rooms: after cutting a hole into the side, first above the sea and then below
    [switch] $Checks, # instead of the usual views: origin shift, diving, on and off, every quality
    [switch] $Land, # instead of the open sea: a moored ship beside a steep shore
    [switch] $Tall, # instead of the usual views: waves far higher than the ship, seen from close to the water
    [switch] $Multithreaded, # render on a separate thread, as the game does with a window
    [switch] $Ready, # the caller has built the probe and checked that no game was open, so scenes can run side by side. Not for -Timing
    [int] $Seconds = 100,
    [string] $GamePath = 'D:\Steam\steamapps\common\From The Depths',
    [string] $Dotnet = (Get-Content (Join-Path $PSScriptRoot '..\..\.dotnet-path') -TotalCount 1)
)
$ErrorActionPreference = 'Stop'
if (!$Ready -and (Get-Process From_The_Depths -ErrorAction SilentlyContinue)) { throw 'From the Depths is already running.' }
$real = Join-Path $env:USERPROFILE 'AppData\LocalLow\Brilliant Skies\From_The_Depths'
if (Test-Path (Join-Path $real 'Move player folder.txt')) { throw 'The game has a player folder move pending. Start it normally once first.' }
if (Test-Path $Out) { throw "$Out already exists. Pick a new folder." }
$managed = (Join-Path $GamePath 'From_The_Depths_Data\Managed').Replace('\', '/')
if (!$Ready) { & $Dotnet build (Join-Path $PSScriptRoot 'Probe.csproj') -c Release -v q -nologo "-p:GameManagedDir=$managed" | Where-Object { $_ -match 'error CS' }
if ($LASTEXITCODE) { throw 'The probe did not compile.' } }

$Out = (New-Item -ItemType Directory -Force $Out).FullName
$player = Join-Path $Out 'From The Depths'
$plugin = Join-Path $player 'Mods\ftd-water-realism-probe'
$null = New-Item -ItemType Directory -Force $plugin
[IO.File]::WriteAllText("$Out\SaveLocation.txt", $Out)
foreach ($k in 'Options.dat', 'Player Profiles') { if (Test-Path (Join-Path $real $k)) { Copy-Item (Join-Path $real $k) $player -Recurse } }
Copy-Item (Join-Path $PSScriptRoot '..\..\build\ftd-water-realism') (Join-Path $player 'Mods') -Recurse
Copy-Item (Join-Path $PSScriptRoot 'bin\Release\netstandard2.1\FtdWaterRealismProbe.dll') $plugin
[IO.File]::WriteAllText("$plugin\plugin.json", '{"name":"FtdWaterRealismProbe","version":"1.0.0","gameversion":"4.4.5.1","filename":"FtdWaterRealismProbe.dll","depends":[],"conflicts":[]}')
[IO.File]::WriteAllText("$plugin\header.header", '{"Authors":"","Version":"00000000-0000-0000-0000-000000000000","ComponentId":{"Guid":"5b1e6f0c-7d0f-4a55-9a43-2f6d7a3b9e11","Name":"FtdWaterRealismProbe"},"Description":"Development only."}')
Copy-Item -LiteralPath $(if ([IO.Path]::IsPathRooted($Blueprint)) { $Blueprint } else { Join-Path $GamePath "From_The_Depths_Data\StreamingAssets\Blueprints\$Blueprint" }) "$Out\ship.blueprint"

function Get-Snapshot {
    $h = @{}
    Get-ChildItem (Split-Path $real) -Recurse -File | Where-Object { $_.Name -notmatch '^Player(-prev)?\.log$' } |
        ForEach-Object { $h[$_.FullName] = "$($_.Length) $($_.LastWriteTimeUtc.Ticks)" }
    $h
}
$before = Get-Snapshot
$game = $null
try {
    $env:SteamAppId = $env:SteamGameId = '268650'
    $env:FTD_WATER_REALISM_PROBE = $Out; $env:FTD_WATER_REALISM_PROBE_TALL = [string][int][bool]$Tall; $env:FTD_WATER_REALISM_PROBE_QUICK = [string][int][bool]$Quick; $env:FTD_WATER_REALISM_PROBE_CHECKS = [string][int][bool]$Checks; $env:FTD_WATER_REALISM_PROBE_ROOMS = [string]([int][bool]$Rooms + [int]($Rooms -and $Holed)); $env:FTD_WATER_REALISM_PROBE_LAND = [string][int][bool]$Land; $env:FTD_WATER_REALISM_PROBE_TIMING = [string][int][bool]$Timing
    $options = @('-batchmode', '-logFile', "`"$Out\unity.log`""); if ($Multithreaded) { $options += '-force-gfx-mt' }
    $game = Start-Process (Join-Path $GamePath 'From_The_Depths.exe') -PassThru -WindowStyle Hidden -WorkingDirectory $Out -ArgumentList $options
    $clock = [Diagnostics.Stopwatch]::StartNew(); $size = 0; $progress = 0
    while ($clock.Elapsed.TotalSeconds -lt $Seconds -and !$game.HasExited) {
        Start-Sleep -Milliseconds 500
        $now = if (Test-Path "$Out\probe.txt") { (Get-Item "$Out\probe.txt").Length } else { 0 }
        if ($now -ne $size) { $size = $now; $progress = $clock.Elapsed.TotalSeconds }
        if ($clock.Elapsed.TotalSeconds - $progress -gt 25) { 'No progress for 25 s, stopping.'; break }
        if ($now -and (Select-String -LiteralPath "$Out\probe.txt" -Pattern ' END$' -Quiet)) { break }
    }
    "ran $([int]$clock.Elapsed.TotalSeconds) s"
}
finally {
    if ($game -and !$game.HasExited) { Stop-Process -Id $game.Id -Force; $null = $game.WaitForExit(10000) }
    $after = Get-Snapshot
    $touched = @(@($before.Keys) + @($after.Keys) | Sort-Object -Unique | Where-Object { $before[$_] -ne $after[$_] })
    if ($touched) { Write-Warning "The real player folder changed: $($touched -join '; ')" } else { "real player folder: untouched ($($after.Count) files)" }
}
if (Test-Path "$Out\probe.txt") { Get-Content "$Out\probe.txt" } else { 'The probe wrote nothing.' }
