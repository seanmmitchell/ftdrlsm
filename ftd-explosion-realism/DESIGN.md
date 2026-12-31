# Design

ftd-explosion-realism replaces the pictures of From the Depths' explosions. A blast inside a hull vents through the breach, a blast at sea lifts the water, and smoke is a volume that rolls, shades itself and lingers.

## Rules

1. **Visuals only.** Damage, physics, AI, sound and network messages stay the game's. We read its state and never write to it, except for the hook in "Explosions of the game", pooled lights of our own, and loose blocks handed back to their pool early (PIECES.md).
2. **The CPU only describes the scene.** It says what went off, where the openings are and where the camera is. Everything that moves lives on the GPU and is never read back.
3. **Every cost has a ceiling.** `Core/Limits` holds them all. Memory is made when the mod starts. A frame allocates nothing.
4. **No blast, no cost.** While `Stage.Alive` is false no picture is submitted.
5. **Fail to stock.** Any error removes our drawing, gives back the game's explosions and logs once.
6. **Independent.** ftd-water-realism may be there, absent, on or off, or be switched in the middle of a blast. We never look for it.

## From a blast to the screen

| Step | Where | What happens |
| --- | --- | --- |
| Note | `ExplosionHook` | The game asks for a picture. We note size and place, and let the game do its sound and network message with an empty prefab |
| Take | `Director`, LateUpdate | Requests within a frame and half a size are one blast. It gets craft, surface, contact and cause |
| Begin | `Stage` | Flash, pressure wave, sparks and fireball start in the same frame. A blast inside a hull shows only its flash |
| Look for vents | `VentFinder` | Sliced. First with the hull as it was, again once its blocks have died, about 0.1 s later |
| Open | `Stage` | Jets leave through the vents and follow the craft |
| Step | `Stage`, LateUpdate | Time passes. Lamps go to `LightPool` |
| Fill | `Stage`, onPreRender | Clouds, births, waves and marks are written into a `Picture` |
| Render | `BlastGpu`, render thread | Simulates and draws |

Births wait in `Stage` until a picture takes them, so nothing is lost in a frame without one. Parcels are stored relative to their cloud. A shift of the game's origin therefore changes numbers on the CPU only.

## The method

**Parcels carry, grids show.** Gas is some thousands of soft lumps that fly by simple rules: thrown out, braked by the air, lifted by their heat, stirred by a swirl, sheared by the wind. Each picture they are painted into a small 3D grid that fits their cloud. The grid is lit and marched by view rays with fine noise on top.

Why, by realism per millisecond:

- **A true fluid grid** needs 20 or more pressure passes over the same cells per step, and a vent jet leaves any box that is fine enough. Too dear for more than one blast.
- **A formula for a ball of fire** is cheap, but cannot follow a breach, a deck, wind or another blast.
- **Sprites** follow everything, but look like cards. Dark smoke over fire needs sorting, and close up many layers cover the screen.
- **Painted grids** keep the freedom of particles. Smoke hides fire correctly, blasts merge, and shade and glow come from the same grid. The cost depends on cells and pixels, both of which have a ceiling.

Sprites (`Wisp`) are kept for what is too thin for a grid: fragment trails, dust skirts, blown spray.

### Order of work on the GPU

1. Copy the picture's colour and depth.
2. Births, movement and each cloud's extent, `FitBoxes`, `Paint`, `Fill`, `Shade`. Then sparks.
3. Sea marks and lamp light on the sea, then pressure waves, at full resolution.
4. `March` at half resolution (a third at Low) into light and distance. `Calm` takes out the grain of the ray starts. Wisps are drawn against that distance.
5. `Over` lays it on the picture, in linear light with a soft shoulder, because the game's picture has 8 bits and no HDR.
6. Glare from the bright parts and the flash itself, small and blurred. Then sparks, sharp.

## Visual elements

| Element | How | Ceiling |
| --- | --- | --- |
| Flash | Pooled Unity point lights for hull and land. They are deferred, so true colours come free. They last as long as the fire glows, and an open hull has one at each of its two largest vents. Our shaders light sea and smoke from the same `Lamp` | 2 / 4 / 6 / 8 lamps |
| Fireball | Hot parcels. Colour from Wien's law, light from the noise and heat of each step. While it is hot its bulges glow and the creases are dark, as it cools the soot covers the bulges and the creases glow on | parcels |
| Smoke | The same parcels once cool. Sun and sky are marched through the grid. Fire glows into it from inside. White steam has filled, bright creases, soot has black ones. Where a blast struck, it smoulders on under the cloud | cells, ray steps |
| Rolling | Swirl in a parcel's velocity, a ring vortex around the rising cap, noise that expands with the cloud and folds slowly | none extra |
| Vent jets | Parcels thrown out of each opening in a narrow cone. Hot, fast core first, then sooty smoke that wells out for 5 s and longer. A hole with less than 4 % of the fire gets none. Strength pulses and dies down. Secondary pops for magazines and fuel | 8 vents a blast |
| Pressure wave | A thin shell that bends the picture behind it, 340 m/s and faster at first. In damp air over the sea, a mist shell behind it for a moment. Pushes parcels it passes | 2 / 4 / 6 / 8 |
| Kicked dust | `Shape.Kick`: random pixels of the depth picture are tried. Where the wave passes just now, dust leaves a hull or land, spray leaves the sea | fixed tries |
| Fragments | Sparks with drag and gravity, glowing by heat. Large ones leave trails of 24 wisps along the same path. Drops where they meet the sea | sparks |
| Broken blocks | Chunks with a physics of their own, drawn with the game's shaders. See PIECES.md | 96 / 256 / 600 / 1200 |
| The game's debris | Groups of blocks that come loose. Followed ones call `Stage.Trail` | 32 pieces |
| Sea, on it | A crown of water round the fire, or a white dome that bristles over a deeper blast. Then a column that ends in points, with fingers that arc over, and a base surge as a flat `Ring` where it falls back. The marks: pale patch under the wave, rings that bend the light, a foam scar for 10 to 20 s | 4 / 8 / 12 / 16 marks |
| Sea, under it | Shallow: dome, then the plume breaks through, dark at its heart. Deeper than about two sizes: a hump, foam and boiling only | as above |

**No two alike.** Size sets counts, speeds, life and the split of soot. `Cause` sets heat and colour: flak is a small flash and a grey-black puff, fuel a slow orange roll with much soot, a magazine white-hot with pops. `Medium` and `Matter` set white, dust, their colour and the kind of sparks. The seed moves everything else.

**Size** is the game's damage radius in metres. Energy goes with size^(10/3).

| Size | Treatment |
| --- | --- |
| below 1.5 m | sparks and a wisp or two, no cloud |
| 1.5 to 5 m | small cloud, 60 to 250 parcels, lamp, no wave |
| 5 to 12 m | middle cloud, trails, wave above 6 m |
| above 12 m | large cloud, everything |

## Data

Defined in `Core/Blast`, `Gpu/Inputs` and `Shaders/Common.hlsli`. The last two are twins.

- **Blast**: one explosion. **Vent**: one opening, in the axes of its craft or turret.
- **Cloud**: one body of gas with one grid and an origin. Several blasts may share it. A slot's stamp changes with every use, and what carries an old stamp dies.
- **Parcel** (64 bytes), **Spark** (48 bytes): two rings. The CPU hands out slots, so the GPU needs no counters. A full ring overwrites its oldest.
- **Emitter**: parcels or sparks to be born in this picture.
- **Lamp, Front, Mark**: lights, pressure waves, traces on the sea.

A parcel's **mass** is the area it would darken, in m². Extinction is mass divided by size³, so a parcel thins as it grows. A ball of radius R needs about 10 to 30 R² in total to be opaque. White and dust are shares of the mass, the rest is soot. **Heat** 1 is about 2300 K, 0.1 no longer glows. Below 0 it is **weight**: -1 falls like water, near 0 it hangs as mist.

The **atlas** is one Rgba16F texture, a row of cubes with fixed places. It holds extinction, and extinction times heat, white and dust. Products filter correctly where cells meet. A cloud is drawn only after its first build, because its place still holds what was there before.

## Ceilings

| | Low | Medium | High | Ultra |
| --- | --- | --- | --- | --- |
| Clouds: large / middle / small | 1 / 4 / 16 | 2 / 8 / 24 | 3 / 8 / 40 | 3 / 8 / 48 |
| Cells per side | 64 / 32 / 16 | 64 / 32 / 16 | 96 / 48 / 24 | 128 / 64 / 32 |
| Cells built per picture | 0.33 M | 0.66 M | 2.0 M | 4.3 M |
| Parcels / sparks | 8 k / 2 k | 16 k / 4 k | 33 k / 12 k | 66 k / 33 k |
| Steps per ray / per picture | 16 / 4 M | 24 / 10 M | 36 / 24 M | 56 / 60 M |
| Resolution | 1/3 | 1/2 | 1/2 | 1/2 |
| Video memory without picture copies (calculated) | 14 MB | 22 MB | 75 MB | 170 MB |

When one is reached:

- **Clouds.** A blast within 0.7 sizes of a living cloud joins it. Otherwise it takes a free slot of its class, then a smaller class, then the slot of the cloud worth least (size on screen times what is left of its life), if the blast is worth more. Otherwise it gets sparks only.
- **Cells.** Clouds take turns by size on screen times time since their last build. Young ones come first. Old smoke may wait several pictures. No cloud may starve.
- **Ray steps.** Steps of all clouds shrink together, never below 8, and that floor wins over the budget. Counted worst case, 11 clouds across a 2560 x 1440 picture: Low 10 M, Medium 22 M, High 26 M, Ultra 62 M.
- **Parcels, sparks, emitters.** Counts are scaled before the ring runs over what is still visible. `Stage.Dropped` counts refusals and the overlay shows it.

Targets at High, 1440p, RTX 4070 Ti SUPER: under 1 ms GPU in a typical fight, under 0.2 ms CPU. See "Measured and not" for how far it is from that.

## Explosions of the game (4.4.5.1)

- All go through `ExplosionVisualiser._instance`. We put a subclass there that is made at run time and calls us, then the object that was there before. Research ran this in the game's own Mono, not yet in the game.
- The game shows at most 5 in 0.5 s. We see all of them, before that limit.
- Requests come on the main thread, several per frame, often before the damage is known. Only take a note there.
- Pictures of ammunition and fuel blocks ask for size 2 to 6 whatever burned. The true size is in `ExplosionRegulator.Forces` for one physics step (host only). `Stage.Grow` takes it. This is the magazine blast that players look forward to.
- The nuclear blast uses a prefab of its own (`R_MuzzleFlashExplosion.NuclearExplosion`).
- A killed block stays in the grid with `IsAlive` false. That is how a hole is known. `AllBasicsRestricted.Dead` lists them in order.
- Left alone in version 1: muzzle flashes, EMP, plasma, lasers, block smash, impacts, shell splashes, ship fires.
- The game's second cameras show no blasts while the mod is on.

### Vents

`VentFinder` floods from the blast through cells without a whole block, and joins the faces where it gets out into vents.

- A cell is outside when 3 of its 6 axes are clear. Blocks that this blast broke count as whole here, or a cell between two fresh holes would be "outside" and both holes one. When up and one side are clear and a third axis is lost only to such blocks, it is outside too.
- A ray that ends at its length limit counts as blocked, or a long hold looks like open air. But in the middle of a ship 64 m wide nearly every ray ends that way, and no breach there was ever found. So when the rays that got lost would decide it (clear and lost together make 3), they are followed to the edge of the craft, up to 200 m. Each only once. In a hold there are only two of them.
- A hole over the edge of the deck becomes two vents, one up and one sideways, when each has at least 3 m² and a quarter of the larger, and their middles are over 2.2 m apart. A hole in a slope of steps stays one.
- Nothing gave way after 0.5 s: a blast of 8 m or more, a magazine or fuel presses through the joints. `Seams` goes straight out from it, up and to four sides, and takes the two places above water where the skin is nearest and thinnest, no further away than the blast is large. They are vents of 1.2 m² with nothing torn, which makes long, thin, sooty jets. Without them an ammunition explosion of 15 m in an armoured hull showed nothing at all.
- A blast in a closed room gets 0.6 ms a frame for its first 0.25 s, so that the fire comes out with the pieces, and blocks that die while the cells are still being read are part of the first answer.
- Otherwise the budget is 0.15 ms a frame for all blasts together. None for blasts below 4 m or beyond `HullRange`. The flood stops after 800 cells.

## Beside ftd-water-realism

| Rule | Because |
| --- | --- |
| Draw at `AfterForwardAlpha`, main camera only | Before it, stock sea, haze and clouds would cover us |
| Our buffer stays last there, checked every 0.5 s and at once when the number of buffers changes | ftd-water-realism learns the sky at the same event and would learn our smoke. Most of all from its first 16 pictures |
| Set `forceIntoRenderTexture`, never put it back | ftd-water-realism puts back what it found, perhaps false, while we still draw |
| Own copies of colour and depth | Its copies may be stale |
| Our copies are made anew when size or format change | A copy between unlike textures does nothing and says nothing |
| Compare with the depth that is bound | It holds hulls and both kinds of sea. `_CameraDepthTexture` probably does not |
| Own pipeline state; `Unbind` before `End` | It remembers its last targets. A texture still bound as one reads as zero |
| No device context on the main thread, not even in a constructor | With a window the game renders on another thread |
| Pieces are on layer 27 and drawn for the main camera only | Its camera above the deck looks at layer 31, and must not take our pieces for the deck |
| Lamps are point lights | It takes the brightest directional light for the sun |
| Never touch waves, the sea's meshes or its shader globals | Physics reads the first, ftd-water-realism hides the second |
| Marks on the sea are drawn, not simulated | Works on both seas. `FtdExplosionRealism.Api` tells other mods of each blast, should they want to answer |

Accepted: our smoke covers glass, clouds and other particles that are nearer. The far sea has no depth, so a distant cloud is cut at sea level.

Keys: Ctrl+Home on and off, Ctrl+Shift+Home quality, Shift+Home figures. The game uses every F key but F8. `Key` in `ftd-explosion-realism.json` changes it.

## Files

| Folder | What |
| --- | --- |
| `src/Core` | `Blast`, `Limits`, `Maths`, `VentFinder`. `Pieces`, `PieceShapes`, `PieceTypes`, `PieceWriter`. No Unity types |
| `src/Gpu` | `Stage` (what lives) and `Stage.Effects` (waves, water, trails), `Stage.Pieces` (smoke and splashes of pieces), `BlastGpu` and `BlastGpu.Effects` (passes), `Inputs` (twin of `Common.hlsli`), `D3D11`, `GpuClock`. No Unity types |
| `src/Shaders` | `Parcels`, `Clouds`, `Grid` for gas. `Wisps`, `List`, `Sparks`, `Waves`, `Sea`, `Glare`, `Effects` for the rest |
| `src/Game` | `Plugin`, `Settings`, `Overlay`, `Api`. `ExplosionHook`, `NukeHook`, `BlastTracker` note blasts. `HullGrid`, `HullWatch`, `Surroundings` read the world. `DebrisTrails`, `LightPool`. `PieceDirector`, `PieceWatch`, `PieceMesh` for broken blocks. `Director` runs it, `GpuHost` meets the render thread |
| `tests`, `tools` | See below |

`bin`, `obj` and `build` are shared, so two people who work at once need a copy each.

## Tests

- **`tests`** run the real GPU code on the processor (WARP). Layout twins, atlas places, ceilings, finite numbers in linear light, nothing left at the end, picture untouched when nothing lives, a new size or format of the picture, eight pictures in turn, nothing left when the start fails half way, origin shift, no allocation, vents of known hulls.
- **`tools/Lab`** saves strips over time: `air`, `big`, `breach`, `sea`, `deep`, `volley`, `deck`, `magazine`, `sealed`, `land`, `night`, `inside`. Options for quality, sun, distance and `flip=1`, the upside-down matrix of the game.
- **`tools/Probe`** starts a hidden copy of the game with a throwaway player folder. Only when nobody plays and no other test uses the card.

### Measured and not

In hidden copies of the game (4.4.5.1, one ship, RTX 4070 Ti SUPER, 2560x1440, High), started by `tools/Probe`.

**Seen working:** the hook, all four qualities, on and off, a shift of the origin, the camera inside smoke, blasts in the air, on the sea and in the hull with fire through the breach, and pieces that are blown out with it.

**Times** of the one run that had the card to itself. It is older than the helper threads and the search that follows lost rays:

| Scene | Graphics card, ms | Main thread, ms |
| --- | --- | --- |
| One blast of 12 m | 0.57 to 0.68 | under 0.06 |
| A fight with 15 clouds | 1.28 to 1.50 | 0.1 |
| Hits on a ship, 19 to 78 pieces | 0.83 to 1.12 | 0.45 to 0.70 |

So a fight with that many clouds misses the aim of 1 ms, and pieces miss the one of 0.2 ms. All later runs shared the card with another game, so their times do not count.

**Not known yet**

- Beside ftd-water-realism in the running game. Both were compared by reading only.
- What a blast in a closed hull looks like in the game when it presses through the joints. Only the lab has shown it.
- Blocks that are shot, or that crumble after a fire, from close by. They ran, but the pictures did not show them.
- The pause and multiplayer.
- The tests on the graphics card since the last changes. On the processor all pass.

## Lessons

ftd-water-realism's lessons hold here too. New ones:

- **Winding differs.** The game's matrix for drawing into a texture is upside down, the lab's is not, so culling by winding shows the wrong side in one of them. `BoxVertex` works out the far sides itself.
- **Added alpha is not covering alpha.** ftd-water-realism's blend state adds alpha. For smoke over smoke it must follow the colour's rule, or cover goes past 1 and smoke turns black. The device layer does this now.
- **Dim smoke slower than the straight ray says.** One exponential makes every thick cloud black inside. Light turns many times in smoke, so `Shade` adds a slow part.
- **Average the grain where it is made.** Rays start in a 3 x 3 pattern. Enlarged first, it shows as a checker at fire edges. `Calm` averages it at the low resolution, among pixels of like brightness.
- **Water is not white smoke.** It needs weight, little swelling and bright creases, and it puts fire out. Swelling like gas gave the column a square top. Round noise makes it cotton: its noise is drawn out in strands from a point below the surface and runs along them, its edges are soft, little of it goes high, and what falls back into the sea is gone.
- **Neighbours in a ribbon must agree.** Light, heat and thickness at a joint come from the point both pieces share, and no point dies before the rest. Otherwise straight edges hang in the air. A pressure wave pushes a ribbon only gently, or it breaks into a zigzag.
- **Lamps shine through walls.** The pooled lights throw no shadow, so a blast that is shut in gets a short reach until a vent opens.
- **Kicked dust needs a picture.** It is born where the wave passes on screen, so waves of frames without a picture leave none.
- **Glow follows the creases, not the lumps.** With the noise the same way round all the time, a cooling fire breaks into equal bright discs.
- **A light must end with its fire.** Lamps that died after a third of a second left the ship black beside a burning hole.
- **Pictures take turns.** The game uses eight, so what is read from a `Picture` before it is filled is eight pictures old, and nothing the first time. Lab and tests used one and never saw it.
- **Rebuild by hash.** Copied files carry old times, and shaders were skipped. The compiler compares contents now.
