# Design

## Rules

1. **Never change wave shape.** Buoyancy, AI and multiplayer read wave height from `WaveQuery`, a CPU copy of the water shader driven by the same `WaveSettings`. FtD Water Realism draws exactly that surface and adds to it only for show: wind waves, bow wave, wake, pile-up, shelter and water on deck. Wind waves fade to nothing under the leading ship.
2. **The CPU only describes the scene.** Each picture the main thread notes where ships, waves, light and camera are. The fluid lives and is drawn on the GPU and is never read back.
3. **Every cost has a ceiling.** The quality fixes grids, drops and craft count, and their memory is made at the start and when the quality changes. A full drop buffer overwrites its oldest drops. A step of the fluid allocates nothing, and drawing a picture only a few small objects.
4. **Fail to stock.** Any error removes the mod's drawing and puts the game's own sea back.

## Own shaders without the Unity editor

Unity only loads shaders that its editor compiled. FtD Water Realism avoids that by talking to Direct3D 11 itself:

- `Gpu/D3D11` calls the game's own device through its COM function tables. The device comes from the native pointer of any Unity texture.
- `tools/ShaderCompiler` compiles `src/Shaders` with `d3dcompiler_47.dll`, which is part of Windows. The results are embedded in the mod.
- A `CommandBuffer` at `BeforeForwardAlpha` calls back on the render thread. By then the ships are lit, and glass and effects still have to come.
- `SwapDeviceContextState` puts the mod's pipeline state aside from Unity's, so neither notices the other.

## A picture

| Stage | What happens |
| --- | --- |
| Wind waves | Two inverse FFTs, tiles of 61 m and 7.9 m. The large one also moves the mesh up and sideways, which sharpens its crests. Where it folds over itself, foam appears and lingers |
| Sea | Shallow water on a grid that scrolls with the nearest ship. Hull volume pushed into or out of each cell makes bow wave and wake. Breaking water and wave crests leave foam that stays behind and fades |
| Deck | Shallow water with momentum in the ship's own frame, two steps per 1/60 s, or one at Low. The sea around the hull is an endless reservoir at wave height that streams past at the ship's speed |
| Spray | Hulls and shores that meet a wave, wave tops in the wind and water leaving an edge throw drops, in jets. Drops that hit the ship wet it, drops that fall into the sea leave foam |
| Wet ship | Darkens what is wet, with a film that mirrors the sky in the hollows |
| Draw | Sea mesh, deck water, curtains over the side, then spray |
| Sky | After the game has drawn its atmosphere, the picture's open sky is added to a map of all directions. Every eighth picture, once the map is filled |

The fluid runs in fixed steps of 1/60 s, at most three per picture.

## Parts

| Folder | Job |
| --- | --- |
| `src/Core` | Wave height port, hull map, what stays dry in a hull (`Enclosure`), pose. No Unity types |
| `src/Gpu` | Direct3D layer and `WaterGpu`, which runs the stages above. No Unity types |
| `src/Shaders` | HLSL. `//! cs_5_0 Name` marks an entry point |
| `src/Game` | `WaterDirector` picks craft and fills the inputs, `GpuHost` hooks the camera, `StockSea` hides the game's sea, `DeckView` looks down on the ship, `HullScanner` reads its blocks, `LandScan` reads the height of the land |
| `tests` | Runs the same GPU code on its own device and reads the results back. `cpu` leaves the graphics card alone, `only=` and `part=` run some of them |
| `tools/Lab` | Renders a test ship to PNG in a few seconds. `cpu=1` leaves the graphics card alone, for when someone is playing. `map=` and `sky=` load a hull and a sky saved by the probe |
| `tools/Probe` | Starts the real game with a throwaway player folder and drives a ship through a storm. Saves pictures and times rendering. `-Timing` compares cost only, `-Checks` covers diving, origin shift, on and off, and every quality |

## The surface

- **Whitecaps** need steep waves. `Steep()` is amplitude times frequency. Where it is high, the top few percent of the game's waves break as a whole. On a long gentle swell only its very highest tops do, about half as many, besides the small crests of the wind waves. Wind decides how many break, never how white a breaker is. From 3 m of amplitude on, the top tenth of a wave is a whole hillside, and white all over it looked like snow. There `Whitecaps` goes over to a torn line along the ridge, a few metres wide, with rags of foam below it. `WaveCrest` tells the distance to the ridge.
- **Texture on slopes** is moved along by the height, so that ripples and foam keep their size on a steep face. Seen from above alone they were pulled down it like melted wax. See `LayOn`.
- **Foam** is a texture made once at the start. Each point is traced back through curl noise, as if turbulence had stirred it, which gives a torn net for old foam and lumps for fresh. Density decides how much of the pattern shows.
- **The sky map** starts from the game's fixed sky picture. Directions not seen yet get the average of their height.
- **Chop follows the big waves**: stronger on crests and in gusts, weaker in troughs.

## Obstacles

The game's waves pass through everything, and rule 1 forbids changing them. The sea grid therefore holds only the difference that an obstacle makes, the scattered wave. It is added to the game's wave when drawing.

- The game's waves have a height but no flow. `WaveFlow` estimates one: forward in crests, back in troughs, plus a drift with the wind.
- **Land is a wall.** At its edge the scattered flow is the opposite of the wave's flow, so together nothing passes. That alone gives pile-up in front, reflection, flow around the sides and shelter behind.
- **Hulls** do the same through a source on the sides that meet the wave, because the outline of a ship is finer than the grid and moves.
- `LandScan` reads land heights from the game, 4 m apart and nearest first, for at most 0.25 ms per frame until the area around the grid is known. Over open sea the land code is skipped.

## Spray

- **Veils and droplets.** Torn water and mist are soft and overlap by the hundred, so they are added up at half resolution as thickness and light, then laid over the picture once. Droplets are drawn sharp at full resolution.
- **Spray shades itself.** Torn water and mist add to a coarse 3D grid of how much water is in the air. All drops look through it towards the sun and the sky, so plumes are bright on top and grey below.
- **Water leaves in jets.** Noise along the hull or shore decides where a burst is strong. Even spray looks like steam.
- Sprites thin out from the edges as they age, which turns sheets into threads and threads into drops.

## The deck

`HullScanner` reads the top and bottom of every block column. That gives the outline and the volume under water, but slopes count as full blocks. `DeckView` therefore renders the ship's depth from straight above, one pixel per water cell, when the ship changes, again two seconds later, and then every twenty seconds. Anything higher than the blocks below it is a turret, and water passes there at deck level. Narrow things that stand high above a deck, such as masts, are looked under as well.

## Lessons

- **Read the camera in `onPreRender`.** The game still moves it after `LateUpdate`.
- **Deck depth needs 32 bits.** The GPU rounds 16-bit writes down. At 120 steps per second that drained a closed basin by three quarters in 40 s.
- **A half-cell error in a velocity lookup acts like syrup.** Water on a 4° slope crept at 0.3 m/s. The levelling test found it.
- **Use `GameEvents.FrameShifted`.** `OriginMoved` sounds right but fires every frame.
- **Rays that a wave sends downward meet the next wave.** Mirroring them back into the sky gave hard, pale patches in the middle of waves.
- **Gamma encoding hides invalid pixels.** They turn into plain black. The test that looks for them therefore draws in linear light.
- **The game's sky pictures are dark at the horizon.** What the player sees there is haze, so reflections get the haze colour.
- **Foam needs several scales that never line up.** Two layers of one texture at simple ratios showed a grid from above. Three layers, each turned by another angle, do not.
- **Check what the water mirrors.** The game's reflection picture shows clouds even under a clear blue sky, and the sea looked drab whatever its own colour was.
- **The game draws its atmosphere after the sea.** At `BeforeForwardAlpha` the sky is still black. The map is therefore filled at `AfterForwardAlpha`. The atmosphere also covers whatever left no trace in the depth: spray and falling water ended at the outline of the ship and were invisible against the sky. They are drawn in two parts now, in front of solid things with the sea and against the sky in `Finish`, after the atmosphere. There they also cover smoke that stands before the open sky.
- **The sea goes through every ship.** It is one sheet, and the game cuts only a box around rooms that are pumped dry. `Enclosure` raises the sea layer by layer around the ship's blocks up to where it stands on the hull at rest, and notes the cells that it does not fill: closed rooms, open holds with a high edge, and rooms whose holes lie above the waterline. It looks again when blocks are lost or the ship settles by a metre. Going by the waves instead made sheets of sea hang in a room as soon as one shot had gone through the side. There is no sea there and no wet band on the walls. A block that the sea touches keeps the sea, as it may be a slope. A gap of one block counts as sealed, a larger hole below the waterline floods the ship. Clouds of spray are flat sprites metres wide, and some poke through the plating. An eye in a roofed room therefore sees no spray in front of the walls of a room, only through windows. A camera in a dry room counts as above water, or the game's own sea came and went there with every wave.
- **From under water the order turns round.** The game then draws its own sea after ours would have been, so spray added in `Finish` lay on top of the surface. With the eye below the waves, `Draw` does both parts and `Finish` adds nothing. The game draws its surface nearly clear where a ship is right behind it, and spray shone through there in pure white, so `Sunk` dims it by the water between. `SunLight.w` says how deep the eye is. Do not go by `DrawSea` for this: it is also off above water when only our sea is switched off.
- **The probe moves the camera late.** The game picks its look above or under water early in the frame, from where its own camera is, up to 500 m away in probe runs. Pictures from below then showed no sea at all, with the mod or without. The probe now places the camera early as well. The first picture after a jump is still wrong, in the plain game too (`-Checks`, `dive-*`).
- **The game draws two seas.** Besides its wave mesh there is a flat sheet out to the horizon (`mBrimMesh`), drawn only while the camera is above the waves. Outside it hides under ours. Inside a ship it lay in the rooms as a clear pane, except where the game's own box for pumped rooms cut it away, so tests on a ship with pumps did not show it. `StockSea` takes both away and puts both back. Test the inside with that box switched off (`-Rooms` does so in the swell, `-Rooms -Holed` throughout).
- **Water in a flooded hull is dark and nearly still.** Holes shot through the bottom had edges like a bow, so the hull filled with foam and spray, a white shape as large as the ship. A hole with ship all round it now pushes the sea aside like the ship itself, and water with walls on three sides loses the foam that is left.
- **Ripples mirror the sky higher up than flat water does.** At a low angle mostly the sides that lean towards the eye show. Without that, waves got streaks in the colour of the horizon haze.
- **Fine ripples must not bend what lies under water.** They grind it into dots. Only the larger slopes do.
- **Height alone does not make a whitecap.** Whitening every high top of a gentle swell left many white patches on a sea that looks flat from above. None at all looked dull and the user wanted some back, so about half remain. Look at every change from high up too, in a calm.
- **Direct3D ignores a wrong clear without a word.** `ClearUnorderedAccessViewFloat` does nothing to a structured buffer. The spray counter was therefore never emptied, only added to, and kept making foam wherever spray had ever been, on a grid that follows the ship: a white blotch that sailed along. New memory is not empty on a real card either, though it is on the processor, so tests that pass with `cpu` must also pass on the card.
- **Wet steel is not a mirror.** With the full rise of reflection at shallow angles, a dark hull seen along its side turned into a flat sheet of sky with a jagged top. Only a film of standing water mirrors now. Sides get darker and keep their pattern, and dry upwards over a metre or two.
- **Slopes taken from the depth must stay on one surface.** `ddx` and `ddy` compare pixels across a corner. The nonsense slope there gave rows of bright dots, 14 times too bright. `NormalAt` picks the neighbour on the same surface.
- **Do not count one push twice.** The bow wave already heaps water up against the bow. A wave that then climbed the side by its own speed as well stood 3 m high on the foredeck as a lump. The climb is now what is left after the bow wave. Deep water on deck also takes the colour of the sea: behind it lies more sea, not the bare sky that the scene copy shows there.
- **Constants tuned on top of a fault hide it.** The shading of spray looked right only because the counter was overfull. After the fix it had to be tuned again (`Hangs` in `Spray.hlsl`, falling spray in `Sea.hlsl`).
- **The game draws hulls for its own cameras only.** `ChunkMesh` names the camera when it queues a hull, so a camera of ours sees just the loose parts, such as propellers. Only those counted as deck. `DeckView` therefore queues the hull's meshes for its own camera, and a block of which the picture shows nothing keeps its block height.
- **Under the sea there is only sea.** A flooded deck filled up to the surface and was drawn as a tower of water, 8 m high above every propeller of a submarine. Decks hold `DEEP` (4.5 m) at most, and hulls under water have no wet shine.
- **Only one water over a deck.** The sea sheet and the deck's own water were both drawn there, at different heights, and the sea cut through turrets with hard edges. `Decked` now leaves the sea out up to `DEEP` above a deck. The deck's water meets the sea at the rim, and rises to it as a wave comes to bury the ship. It has to meet it along the ship's own upright, or a heeled ship shows gaps. Not in a hold that keeps the sea out, and not when water on deck is switched off. Both went wrong at first. A test covers the hold.
- **A curtain of falling water is not a wall.** Drawn as a closed sheet with a foam pattern it looked printed on the hull. `FallVertex` takes the mean flow over some metres of edge, so it thins out at its ends, and `FallAt` breaks it into streams that differ in length, clear at the lip and white below. Only neighbours that are an edge themselves, at the same height, count towards that mean. At first all did, and water running past a funnel on the deck poured down inside it, into a dry hull. It reads whole cells, as blended ones mixed in the water beside a dry roof and hung a strip from its corner.
- **Water runs into an open hatch, but none shows in the hull.** The deck solver lets it go in, and the drawing leaves it out: no curtain over an edge that leads into a dry hold, no lip that hangs into it, and no surface stretched from the deck to the water at the bottom of the shaft. An eye deep in a shaft counts as inside, so it sees no spray there either. Most runs have a dry deck in the calm and prove nothing about this: look for the deck volume in the probe's log.
- **The game's box of dry air is as large as the whole ship.** At the waterline the hull is narrower, and a strip of sea beside it was missing. Where the rooms of the ship are known, the box is used only if there is water inside, and only takes water that has walls around it.
- **A keel in the air has sea below it.** A ship that was just dropped in, with its waterline still under the keel, counted all air under its overhanging sides as dry, and the sea was missing there for some seconds. `Enclosure` takes the lowest layer as flooded then.
- **The game's fog bank comes after our sea.** The plain game draws that fog first and its own sea on top, which adds the fog by itself. Ours is there earlier, and the fog bank took it for a flat sheet: a near wave above the horizon got the fog of the sky, a grey band with a hard edge right across the picture. Between our two command buffers `_CameraDepthTexture` therefore also holds the sea, up to 2.5 km away. Beyond that the flat sheet is right, and without its fog a pale line showed along the horizon. The second buffer sets the texture back. The depth buffer itself holds our sea at any distance, because the sea is drawn into it.
- **Players scale the waves.** The game has a wave factor in its creative settings, up to three and more, so a storm of 3 m becomes 9 m. The probe sets it to 1. Look at 9 m and more as well.
- **A hull that is put somewhere has not moved.** The sea is pushed by the change of the hulls from step to step. A ship that the game or the player moved, that was just spawned or that vanished changed the hulls too, and its whole outline splashed and stayed behind in white. `CraftBody.Follow` tells sailing from being put, and `Sudden` skips the push for that step and takes the old foam along.
- **The game loads mods on a worker thread.** The main thread already runs frames then, so `LateUpdate` could come before `Awake` was done, and that error switched the mod off for the session. `Plugin` now hands its start to the main thread, and `WaterDirector` skips frames until it is `prepared`.
- **The device context belongs to the render thread.** The water is made on the main thread, at a start, after the map and at every change of quality, while the render thread draws. Making things there is safe, clearing them is not, so new memory is cleared at the first picture.
- **Never lose an event in a frame without a step.** Above 60 pictures a second many frames have none, and nothing at all runs while paused. A shift of the origin that arrived in one was forgotten.
- **A hull has to be near the surface to stir it.** Hull volume alone let a submarine 40 m down draw a full wake.
- **Mist right in front of the camera is a grey film.** It fades out over the last 16 m.
- **Time the whole frame.** The stock reflection is rendered from `LateUpdate`, not by the main camera, so timing one camera hides it.

## Stock water, as found in 4.4.5.1

- Unity 6000.3.18f1, built-in pipeline, deferred shading, Direct3D 11, gamma colour space.
- Planar reflection renders the scene a second time. A third camera renders depth from above for shore foam. Both stop while FtD Water Realism draws the sea.
- Waves fade with distance from the camera: `exp(-distance * 5 / 1200)`.
- Stock splashes fire for projectiles only. Hulls make none.
- Daylight is nearly all flat ambient light (0.86 against a sun of 0.65). `FrameData.Light` moves part of it to the sun, or water looks painted.

## Next

1. Several deck levels per column, so that covered decks can flood.
2. Splashes from shells and falling debris in the ship-wave grid.
3. Sound for breaking waves and runoff.
