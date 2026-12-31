# FtD Water Realism

A water mod for **From the Depths**, built on a fluid simulation that runs on the graphics card.

- **The sea** carries wind waves of every size down to ripples. Light shines through the crests, and the water mirrors the sky you actually see, clouds and sunset included.
- **Crests break.** The highest waves turn white at the lip and leave a torn net of foam behind. The stronger the sea, the more of them break, and the wind tears mist and droplets off the top. On waves as high as a house only the ridge breaks, with torn foam running down the face.
- **Ships move the water.** Hulls push up a bow wave and leave a wake. Bows that slam into a wave throw spray.
- **Waves crash into large objects.** At hulls, rocks and steep shores the water piles up and bursts, runs around the sides and is calmer behind.
- **Waves come aboard.** Water that tops the rail floods the deck, surges as the ship rolls, runs around the superstructure and pours over the side in uneven streams.
- **Wet ships look wet**, then dry.
- **Dry hulls stay dry inside.** The sea shows only in rooms that it can really get into, such as through a hole in the side.

It changes visuals only. The big waves keep the exact shape that buoyancy, AI and multiplayer use, and other players do not need the mod. The wind waves on top are for show: about 2 cm in a calm and 25 cm in a storm. They fade out around the nearest ship, so its waterline is right.

## Cost

Slightly less than the stock sea, because the stock sea renders the scene a second time for its reflections and FtD Water Realism does not.

| Whole frame, storm, one ship of 8,531 blocks | Median |
| --- | --- |
| Stock sea | 8.46 ms |
| FtD Water Realism, High quality | 8.03 ms |

Averages of six alternating runs at 2560 x 1440 on an RTX 4070 Ti SUPER and Ryzen 9 7950X. FtD Water Realism was cheaper in all six, by 0.43 ms on average. Of its own cost, 1.2 to 1.8 ms is on the GPU and 0.1 to 0.2 ms on the CPU. Every twenty seconds one frame takes 1 to 4 ms longer, when the mod looks down on the ship to see how its deck and turrets lie.

Checked again on 31 December 2026, after the rework of big waves, waterfalls and haze: again cheaper in all six pairs, by 0.3 to 1.4 ms in the five that nothing else disturbed (9.5 against 10.2 ms on average), with 1.5 to 1.7 ms on the GPU. The table is older.

## Build and install

Needs Windows, the .NET 10 SDK and your own copy of the game. The Unity editor is not needed. Close the game first.

```powershell
.\Build.ps1 -Install
```

To remove the mod, delete `Mods\ftd-water-realism` from the player folder (`%USERPROFILE%\AppData\LocalLow\Brilliant Skies\From_The_Depths`).

## Controls

| Keys | Action |
| --- | --- |
| Ctrl+F7 | Mod on or off, for comparing with the stock sea |
| Ctrl+Shift+F7 | Cycle quality: Low, Medium, High, Ultra |
| Shift+F7 | Show cost |

`ftd-water-realism.json` appears beside the DLL after the first run. It also has switches for the sea, deck water and spray, and a spray amount from 0 to 3.

## Limits

- Needs Direct3D 11 and was built for game version 4.4.5.1. With "force CPU ocean", or if a game update changes the waves, the mod stands down and the stock sea stays.
- Under water you see the game's own surface.
- Waves only react to obstacles on the ship-wave grid around the nearest ship, or around the camera if no ship is near. A shore far from both gets surf foam only. Fortresses and other craft count as hulls, up to the number of craft for the quality.
- Shelter behind an obstacle is only for show too. A ship there still rides the game's full waves.
- Water lies on the topmost surface of each column, so a deck under a roof stays dry.
- Turrets do not hold water back. It passes beneath them at deck level.
- One to four ships near the camera get deck water, depending on quality.

## With other mods

This is one of a [set of realism mods](../README.md). It works alone and never looks for the others. Drawing happens in two command buffers on the main camera, at `BeforeForwardAlpha` and `AfterForwardAlpha`. The second one also reads the sky for reflections, so a mod that draws smoke or haze should come after it there. While the game's fog bank is on, the global `_CameraDepthTexture` also contains the sea in between, up to 2.5 km away, so that the fog bank fogs each wave by its real distance. The second buffer sets it back. The depth buffer itself also holds the sea and the water on deck, at any distance. While the camera is above the waves, the game's own sea is taken away.

How it works, and how to test it without starting the game: [DESIGN.md](DESIGN.md).
