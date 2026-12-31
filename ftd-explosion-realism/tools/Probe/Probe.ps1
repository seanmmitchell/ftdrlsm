<#
.SYNOPSIS
Set off blasts in a windowless, muted copy of the game, and save strips of pictures, figures and timings.
.DESCRIPTION
Uses the mod in build\ftd-explosion-realism, so run Build.ps1 first. It uses the graphics card. The game runs against a throwaway
player folder: it reads SaveLocation.txt from its working directory. The real folder must stay untouched, because
entering the designer makes the game prune old autosaves. The script checks that at the end. The game is stopped, never
asked to quit, because a normal exit would write the throwaway profile to the Steam Cloud backup.
.EXAMPLE
./Probe.ps1 -Out C:\temp\blasts -Quick
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Out,
    [string] $Blueprint = 'Neter\DWG\Plunderer.blueprint',
    [switch] $Sunny, # blasts under a clear sky, where white water is brightest
    [switch] $Quick, # one blast in the air, one on the water, one inside the ship, and one in the sea beside a deck that lies awash
    [switch] $Timing, # instead of pictures: pairs of render times under steady fire, mod on and off
    [switch] $Checks, # instead of pictures of blasts: on and off, every quality, origin shift, pause, camera in smoke, many blasts
    [switch] $Pieces, # instead of pictures of blasts: blocks that are blown out, shot and burned, with and without our pieces. Needs about -Seconds 420
    [switch] $CookOff, # instead of pictures of blasts: only the ammunition with the largest explosion, and of that the block nearest to the skin
    [switch] $Fire, # instead of pictures of blasts: a ship that burns, with the game's flames and with ours, on and off, a hit through the hull beside it, and the time it costs
    [switch] $Smoke, # instead of pictures of blasts: missiles, jets and engines. Needs a craft that has them, such as Neter\GT\Lamprey.blueprint
    [switch] $Options, # instead of pictures of blasts: works our tab in the game's options. The interface is only drawn in a window, so this one has a window, on a desktop of its own that is never shown
    [switch] $Water, # load ftd-water-realism as well, from its own build folder
    [switch] $Multithreaded, # render on a separate thread, as the game does with a window
    [int] $Seconds = 200,
    [string] $WaterBuild,
    [string] $GamePath,
    [string] $Dotnet
)
$ErrorActionPreference = 'Stop'
if (!$WaterBuild) { $WaterBuild = Join-Path $PSScriptRoot '..\..\..\ftd-water-realism\build\ftd-water-realism' } # Windows PowerShell does not know $PSScriptRoot in the defaults above
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
function Read-LocalPath([string] $Name) { $f = Join-Path $root $Name; if (Test-Path -LiteralPath $f) { (Get-Content -LiteralPath $f -TotalCount 1).Trim() } }
if (!$GamePath) { $GamePath = Read-LocalPath '.game-path' }
if (!$GamePath) { throw 'Pass -GamePath, or put it in .game-path.' }
if (!$Dotnet) { $Dotnet = Read-LocalPath '.dotnet-path' }
if (!$Dotnet) { $Dotnet = 'dotnet' }
$mode = @(if ($Sunny) { 'sunny' }; if ($Fire) { 'fire' }; if ($Quick) { 'quick' }; if ($Timing) { 'timing' }; if ($Checks) { 'checks' }; if ($Pieces) { 'pieces' }; if ($CookOff) { 'cook-off' }; if ($Smoke) { 'smoke' }; if ($Options) { 'options' }) -join ''
if ($mode -notin '', 'sunny', 'quick', 'timing', 'checks', 'pieces', 'cook-off', 'smoke', 'fire', 'options') { throw 'Pick one of -Sunny, -Quick, -Timing, -Checks, -Pieces, -CookOff, -Smoke, -Fire and -Options.' }

# Everything that could harm the player's own game is refused before anything is written.
if (Get-Process -Name From_The_Depths -ErrorAction SilentlyContinue) { throw 'From the Depths is already running.' }
# Another game beside this one falsifies every time, and this one would slow that game down. The driver counts use against the
# present clock, so a video on an idle card reads 40 %. What counts is the share of the whole card. nvidia-smi comes with the
# driver; on other cards nothing is checked.
if (Get-Command nvidia-smi -ErrorAction SilentlyContinue) {
    $busy = (1..6 | ForEach-Object { $v = (nvidia-smi --query-gpu=utilization.gpu,clocks.gr,clocks.max.gr --format=csv,noheader,nounits | Select-Object -First 1) -split ','; [double]$v[0] * $v[1] / $v[2]; Start-Sleep -Milliseconds 400 } | Measure-Object -Average).Average
    "graphics card before the start: $([math]::Round($busy, 1)) % of it in use"; if ($busy -gt 12) { throw 'Something else is using the graphics card, so no run now.' }
}
$redirect = Join-Path $GamePath 'SaveLocation.txt'
$usual = Join-Path $env:USERPROFILE 'AppData\LocalLow\Brilliant Skies'; $watched = @($usual)
$real = Join-Path $usual 'From_The_Depths'
if (Test-Path -LiteralPath $redirect) { $real = Join-Path (Get-Content -LiteralPath $redirect -TotalCount 1).Trim() 'From The Depths'; $watched += $real }
$watched = @($watched | Where-Object { Test-Path -LiteralPath $_ })
if (!(Test-Path -LiteralPath $real)) { throw "The player folder $real was not found, so it could not be watched." }
if (Test-Path -LiteralPath (Join-Path $real 'Move player folder.txt')) { throw 'The game has a player folder move pending. Start it normally once first.' }
$Out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Out).TrimEnd('\')
if (Test-Path -LiteralPath $Out) { throw "$Out already exists. Pick a new folder." }
foreach ($no in $watched + $GamePath) { if ("$Out\".StartsWith($no.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) { throw "$Out lies inside $no. Pick a folder elsewhere." } }
$mods = @(Join-Path $root 'build\ftd-explosion-realism'); if ($Water) { $mods += (Resolve-Path -LiteralPath $WaterBuild).Path }
foreach ($m in $mods) { if (!(Test-Path -LiteralPath (Join-Path $m 'plugin.json'))) { throw "No built mod in $m. Run its Build.ps1 first." } }
$ship = Join-Path $GamePath "From_The_Depths_Data\StreamingAssets\Blueprints\$Blueprint"
if (!(Test-Path -LiteralPath $ship)) { throw "No blueprint at $ship." }
$managed = (Join-Path $GamePath 'From_The_Depths_Data\Managed').Replace('\', '/')
& $Dotnet build (Join-Path $PSScriptRoot 'Probe.csproj') -c Release -v q -nologo "-p:GameManagedDir=$managed" | Where-Object { $_ -match 'error' }
if ($LASTEXITCODE) { throw 'The probe did not compile.' }

$null = New-Item -ItemType Directory -Path $Out
$player = Join-Path $Out 'From The Depths'
$plugin = Join-Path $player 'Mods\ExplosionRealismProbe'
$null = New-Item -ItemType Directory -Path $plugin
[IO.File]::WriteAllText("$Out\SaveLocation.txt", $Out)
foreach ($k in 'Options.dat', 'Player Profiles') { $f = Join-Path $real $k; if (Test-Path -LiteralPath $f) { Copy-Item -LiteralPath $f -Destination $player -Recurse } }
foreach ($m in $mods) { Copy-Item -LiteralPath $m -Destination (Join-Path $player 'Mods') -Recurse }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'bin\Release\netstandard2.1\ExplosionRealismProbe.dll') -Destination $plugin
[IO.File]::WriteAllText("$plugin\plugin.json", '{"name":"ExplosionRealismProbe","version":"1.0.0","gameversion":"4.4.5.1","filename":"ExplosionRealismProbe.dll","depends":[],"conflicts":[]}')
[IO.File]::WriteAllText("$plugin\header.header", '{"Authors":"","Version":"00000000-0000-0000-0000-000000000000","ComponentId":{"Guid":"cb1d9858-a14c-4c3f-bc99-021611a6a9c0","Name":"ExplosionRealismProbe"},"Description":"Development only."}')
Copy-Item -LiteralPath $ship -Destination "$Out\ship.blueprint"

# A window on a desktop of its own takes no focus and is never seen.
if ($Options) { Add-Type -TypeDefinition @'
using System; using System.ComponentModel; using System.Runtime.InteropServices;
namespace FtdExplosionProbe {
    public static class Desktop {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct Startup { public int cb; public string reserved, desktop, title; public int x, y, w, h, cx, cy, fill, flags; public short show, reserved2; public IntPtr reserved3, input, output, error; }
        [StructLayout(LayoutKind.Sequential)] struct Info { public IntPtr process, thread; public int pid, tid; }
        [DllImport("user32", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr CreateDesktopW(string name, IntPtr device, IntPtr mode, int flags, uint access, IntPtr security);
        [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool CreateProcessW(string app, string line, IntPtr a, IntPtr b, bool inherit, int flags, IntPtr environment, string folder, ref Startup startup, out Info info);
        static IntPtr kept; // the desktop goes away with this script
        public static int Start(string exe, string arguments, string folder) {
            kept = CreateDesktopW("ftd-explosion-probe", IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero); if (kept == IntPtr.Zero) throw new Win32Exception();
            var startup = new Startup { desktop = "ftd-explosion-probe" }; startup.cb = Marshal.SizeOf(startup); Info info;
            if (!CreateProcessW(exe, "\"" + exe + "\" " + arguments, IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, folder, ref startup, out info)) throw new Win32Exception();
            return info.pid;
        }
    }
}
'@ }

function Get-Snapshot {
    $h = @{}
    Get-ChildItem -LiteralPath $watched -Recurse -File -Force | Where-Object { $_.Name -notmatch '^Player(-prev)?\.log$' } |
        ForEach-Object { $h[$_.FullName] = "$($_.Length) $($_.LastWriteTimeUtc.Ticks)" }
    $h
}
$before = Get-Snapshot
$game = $null; $names = 'SteamAppId', 'SteamGameId', 'FTD_EXPLOSION_PROBE', 'FTD_EXPLOSION_PROBE_MODE'
try {
    if (Get-Process -Name From_The_Depths -ErrorAction SilentlyContinue) { throw 'From the Depths was started in the meantime.' }
    $env:SteamAppId = $env:SteamGameId = '268650'; $env:FTD_EXPLOSION_PROBE = $Out; $env:FTD_EXPLOSION_PROBE_MODE = $mode
    $arguments = @('-batchmode', '-logFile', "`"$Out\unity.log`""); if ($Multithreaded) { $arguments += '-force-gfx-mt' }
    $exe = Join-Path $GamePath 'From_The_Depths.exe'
    $game = if ($Options) { Get-Process -Id ([FtdExplosionProbe.Desktop]::Start($exe, "-screen-fullscreen 0 -screen-width 1600 -screen-height 900 -logFile `"$Out\unity.log`"", $Out)) }
        else { Start-Process $exe -PassThru -WindowStyle Hidden -WorkingDirectory $Out -ArgumentList $arguments }
    $null = $game.Handle # keeps the id ours until we are done
    $clock = [Diagnostics.Stopwatch]::StartNew(); $size = 0; $progress = 0; $ended = 'time is up'
    while ($clock.Elapsed.TotalSeconds -lt $Seconds) {
        if ($game.HasExited) { $ended = 'the game went away by itself, see unity.log'; break }
        Start-Sleep -Milliseconds 500
        $now = if (Test-Path -LiteralPath "$Out\probe.txt") { (Get-Item -LiteralPath "$Out\probe.txt").Length } else { 0 }
        if ($now -ne $size) { $size = $now; $progress = $clock.Elapsed.TotalSeconds }
        if ($clock.Elapsed.TotalSeconds - $progress -gt 25) { $ended = 'no progress for 25 s'; break }
        if ($now -and (Select-String -LiteralPath "$Out\probe.txt" -Pattern ' END$' -CaseSensitive -Quiet)) { $ended = 'complete'; break }
    }
    "ran $([int]$clock.Elapsed.TotalSeconds) s: $ended"
}
finally {
    if ($game -and !$game.HasExited) { Stop-Process -Id $game.Id -Force; $null = $game.WaitForExit(10000) }
    foreach ($n in $names) { Remove-Item "env:$n" -ErrorAction SilentlyContinue }
    $after = Get-Snapshot
    $touched = @(@($before.Keys) + @($after.Keys) | Sort-Object -Unique | Where-Object { $before[$_] -ne $after[$_] })
    if ($touched) { Write-Warning "The real player folder changed: $($touched -join '; ')" } else { "real player folder: untouched ($($after.Count) files)" }
}
if (Test-Path -LiteralPath "$Out\probe.txt") { Get-Content -LiteralPath "$Out\probe.txt" } else { 'The probe wrote nothing.' }
