# Design

ftd-explosion-realism replaces the pictures of From the Depths' explosions, smoke trails and burning ships, and breaks killed blocks to pieces. A blast inside a hull vents through the breach, a blast at sea lifts the water, and smoke is a volume that rolls, shades itself and lingers.

## Rules

1. **Visuals only.** Damage, physics, AI, sound and network messages stay the game's. We read its state and never write to it, except for the hook in "Explosions of the game", pooled lights of our own, the game's smoke and fire, which go on unseen while ours show (see "Fires that last" and "Smoke that is poured out"), loose blocks handed back to their pool early (PIECES.md), and one switch of the camera (`forceIntoRenderTexture`), which is the only thing never put back.
2. **The CPU describes the scene, the GPU fills it.** It says what went off, where the openings are and where the camera is. The gas of blasts, sparks and spray live on the GPU and are never read back. What is few and large is moved on the CPU and sent anew for each picture: broken pieces, the knots of plumes, fires.
3. **Every cost has a ceiling.** `Core/Limits` holds them, `PieceLimits` those of the pieces, `SmokeWatch` and `FireWatch` how many sources they follow. Memory is made when the mod starts. A frame allocates nothing, but for a little when something new begins to smoke or a craft catches fire.
4. **Nothing going on, no cost.** While `Stage.Alive` is false no picture is submitted.
5. **Fail to stock.** Any error removes our drawing, gives back the game's explosions and logs once.
6. **Independent.** ftd-water-realism may be there, absent, on or off, or be switched in the middle of a blast. We never look for it.

## From a blast to the screen

| Step | Where | What happens |
| --- | --- | --- |
| Note | `ExplosionHook` | The game asks for a picture. We note size and place, and let the game do its sound and network message with an empty prefab |
| Take | `Director`, LateUpdate | Requests within 0.1 s and half a size are one blast. It gets craft, surface, contact and cause |
| Begin | `Stage` | Flash, pressure wave, sparks and fireball start in the same frame. A blast inside a hull shows only its flash |
| Look for vents | `VentFinder` | Sliced. First with the hull as it was, again once its blocks have died, about 0.1 s later |
| Open | `Stage` | Jets leave through the vents and follow the craft |
| Step | `Stage`, LateUpdate | Time passes. Lamps go to `LightPool` |
| Fill | `Stage`, onPreRender | Clouds, births, lamps, waves, marks, fires and plumes are written into a `Picture` |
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

1. Before any sea is drawn, at an event of its own: `KeepSolid` copies the depth of hulls and land, if there will be marks or lamps on the sea. All the rest happens later, at `AfterForwardAlpha`. Copy the picture's colour and depth.
2. Births, movement and each cloud's extent, `FitBoxes`, `Paint`, `Fill`, `Wipe`, `Shade`. Then sparks, then `Kindle` for fires.
3. Sea marks and lamp light on the sea, then pressure waves, at full resolution.
4. `March` at half resolution (a third at Low) into light and distance, then plumes, then flames. `Calm` takes out the grain of the ray starts. Wisps are drawn against that distance.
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
| Pressure wave | A thin shell that bends the picture behind it, 340 m/s and faster at first. In damp air over the sea, a mist shell behind it for a moment. Pushes parcels and plumes it passes | 2 / 4 / 6 / 8 |
| Kicked dust | `Shape.Kick`: random pixels of the depth picture are tried, and where the wave passes just now, dust leaves a hull or land. Spray leaves the sea on the circle where the wave meets it | fixed tries |
| Fragments | Sparks with drag and gravity, glowing by heat. Large ones leave trails of 24 wisps along the same path. Drops where they meet the sea | sparks |
| Broken blocks | Chunks with a physics of their own, drawn with the game's shaders. See PIECES.md | 96 / 256 / 600 / 1200 |
| The game's debris | Groups of blocks that come loose, and single ones that the game kept. Followed ones call `Stage.Trail` | 32 pieces |
| Sea, on it | A crown of water round the fire, or a white dome that bristles over a deeper blast. Then a column that ends in points, with fingers that arc over, and a base surge as a flat `Ring` where it falls back. The marks: pale patch under the wave, rings that bend the light, a foam scar for 10 to 20 s | 4 / 8 / 12 / 16 marks |
| Sea, under it | Shallow: dome, then the plume breaks through, dark at its heart. Deeper than about two sizes: a hump, foam and boiling only | as above |

**No two alike.** Size sets counts, speeds, life and the split of soot. `Cause` sets heat and colour: flak is a small flash and a grey-black puff, fuel a slow orange roll with much soot, a magazine white-hot with pops. `Medium` and `Matter` set white, dust, their colour and the kind of sparks. The seed moves everything else.

**Size** is the game's damage radius in metres. Energy goes with size^(10/3).

**Shown size** (`Stage.Scale.cs`). A fire that fills the whole damage radius suits a magazine, but not every shell of a barrage: in a filmed fight the ship was gone behind it, at 94 % health or better. So what is drawn is smaller, and the table below goes by what is drawn.

- **Cause.** Shells and flak up to 3 m are shown as they are, and of what is above only 45 %: 6 m becomes 4.3, 10 m 6.1, 15 m 8.4. Magazines, fuel and nuclear blasts are shown in full. When the game does not tell the cause it counts as a shell, until `Grow` learns better.
- **Crowd.** Each blast is remembered for about 2.5 s, by its size and by how near it is (half at 60 m). The more there is around a new shell, the smaller it is shown, down to 40 %, and the sooner its smoke goes. One alone loses nothing, about four of 10 m a second already reach the 40 %. Nothing goes below 1.6 m this way, or it would lose its cloud. Magazines, fuel and nuclear blasts are exempt.
- **Light.** A small blast flashes less. All blasts together have as much light as one large one at its first moment (`ShareLight`), and `LightPool` has a ceiling of its own, because in a gamma picture weak lights add up to more than they should. Fires that last are left out of both, or a burning ship would flicker with every hit.
- **Intensity**, the player's setting, multiplies all of it.

**Settings** can change at any time (`SettingsTab`, a tab in the game's own options through its list `FtdOptionsMenuUi.ExtraScreens`, so nothing is patched). The Director hands `Amount` and `Intensity` on every frame and they count from the next blast. All memory is made for one quality, so a new quality starts the mod's graphics afresh. The file is written when the options close.

`Live.Real` keeps the true size. Pieces are thrown by it, vents are looked for with it, and how deep a blast is counts against it.

| Size | Treatment |
| --- | --- |
| below 1.5 m | sparks, on land a skirt of dust, on the sea a splash, no cloud |
| 1.5 to 5 m | small cloud, about 75 to 400 parcels at High and half of that at Low, lamp, trails from 3 m, no wave |
| 5 to 12 m | middle cloud, wave above 6 m |
| above 12 m | large cloud, everything |

### Fires that last

Blocks that burn, and holes out of which a blast still licks. `Stage.Fires` cuts a craft into cubes of 12 m. What burns in one cube is a hearth of up to 64 places 3 m apart. Each place is a flame, and the 32 strongest are drawn. The height of a flame follows from all that burns around it, so a few blocks burn low and a whole deck burns high. Fires grow and die down over a second or so.

`Kindle` turns the flames of a hearth into a small volume of 24 x 32 x 24 cells: how far the fire reaches, the smoke above it, the embers at its foot. `FlamePixel` marches through that at half resolution, between `March` and `Calm`. Noise breaks it into tongues. The noise hangs on the seconds since the gas left the foot, so it rises ever faster and is drawn out on the way, and blocks side by side make one fire. Wind and the speed of the craft bend it.

The black smoke above it is a plume, see below.

`FireWatch` finds what burns. The game keeps one particle system for each craft on fire and makes a particle for every burning block, on the host and on clients alike. Those particles are read about six times a second. Their drawing is switched off, and they are told to go on while unseen, so the fire itself, its spread and its damage stay the game's. Blocks with no free side only glow through, and the others burn on the side that is free.

The tongues are finer than the steps of a ray. So a sample counts together with the one before it, every ray reaches the end of its box, detail finer than a step fades, and `Calm` averages flames more than blasts. A blast keeps its sharp edges: flames mark their pixels in the second channel of the distance.

Ceilings: `Hearths` drawn at once (the largest on the screen first, the others fade), `FlameSteps` for one ray, `FlameBudget` for all rays of a picture. While nothing burns, nothing of this runs.

### Smoke that is poured out

Trails of missiles, exhausts of jets and engines, smoke generators, steam, and the smoke of fires. All of them are long and thin, so a grid would waste its cells and sprites show as cards. `Stage.Plumes` keeps each as a string of **knots**. A knot is born at the source, keeps the speed of the gas for a moment, then hangs in the wind, rises, swells and thins out. Whoever smokes calls `Stage.Puff` once per picture with a key of its own. If the calls stop, the string is cut loose and fades from its old end.

`PlumePixel` marches through the piece between two knots, a cone with round flanks. Noise cuts lumps out of it. The noise hangs on the place where the smoke was born and on its own radius, so lumps swell with the smoke and do not swim. Sun is dimmed by what lies between a step and the skin of the tube, the sky comes from above, a fresh rocket trail glows at the nozzle. Lumps smaller than a pixel are smoothed away, or a distant trail would sparkle.

Close up, a few rules keep it from turning into a grainy wall. A ray searches for the place where it enters and leaves the smoke, as in `MarchPixel`, and the mean of two samples counts for the way between them. It gets its steps by how much of the plume's width it crosses, at least 8 for all of it, and that floor wins over the budget. Lumps finer than a step fade. Wide smoke fades out over up to 14 m before the eye, a thin trail over 3 m. What a cloud hides is decided at every step, over 4 m and more where the cloud is thin: `MarchPixel` leaves how deep its smoke is in the third channel of the distance.

`Game/SmokeWatch` finds the sources. The game keeps every regulated particle system in one list, and each new entry is looked at once, by name. For a source we take over, only the drawing of the game's particles is switched off (`forceRenderingOff`). They still live, so size, life, rate and colour can be read from them, and switching back shows them at once. All fuel engines of the world share one system, and so do all steam vents. There the birth places of new particles are gathered into vents on the craft: at most 64, and only on craft within `Range`. A system cannot be hidden for some engines only. So the particles of our vents are shrunk by 2^16, which can be undone to the last bit, and those of all others keep the game's look. While every one is ours the system is not drawn at all and is read ten times a second, otherwise in every frame. A missile's glowing ribbon goes too, because it shone through a hundred metres of smoke.

**Blasts push it.** The ball of gas takes up room, so the smoke around it goes outwards by as much. What counts is the size at which a blast is shown, not that of its damage. The pressure wave then throws knots on, up to 12 m/s for a blast of 10 m, until the air has braked them. Within two sizes the smoke is stirred for about a second: it widens and thins out, and what hung in the middle is gone. A blast much smaller than the smoke is wide does little, because a knot stands for the whole width. A fast trail has its knots further apart than a blast is wide, so more are put in near it first. The knot at an opening that still smokes stays there. Blasts that are enclosed or deep under water push nothing, and what leaves through a vent only does so by its pressure wave.

Ceilings: 256 plumes, `Knots` in all, `PlumeSteps` for one ray, `PlumeBudget` for a picture. Of the sources only the nearest are taken over, 112 at most, and the others keep the game's smoke. When there is only smoke and fire and no cloud, the passes for parcels are skipped, and when none of the smoke is in view the card does nothing at all.

## Data

Defined in `Core/Blast`, `Gpu/Inputs`, `Gpu/Swell` and `Shaders/Common.hlsli`. The last is the twin of the two before it.

- **Blast**: one explosion. **Vent**: one opening, in the axes of its craft or turret.
- **Cloud**: one body of gas with one grid and an origin. Several blasts may share it. A slot's stamp changes with every use, and what carries an old stamp dies.
- **Parcel** (64 bytes), **Spark** (48 bytes): two rings. The CPU hands out slots, so the GPU needs no counters. A full ring overwrites its oldest.
- **Emitter**: parcels or sparks to be born in this picture.
- **Lamp, Front, Mark**: lights, pressure waves, traces on the sea.
- **Hearth, Flame**: a part of a fire that lasts, and one flame of it. **Puff**: a tube of smoke between two knots of a plume.
- **Swell**: the waves of the sea, as the numbers of the game's own formula.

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
| Fires drawn | 6 | 10 | 16 | 24 |
| Their steps per ray / per picture | 18 / 2 M | 28 / 5.5 M | 40 / 13 M | 56 / 34 M |
| Knots of plumes | 1 k | 2 k | 3 k | 4 k |
| Their steps per ray / per picture | 7 / 2 M | 10 / 5 M | 14 / 11 M | 22 / 28 M |
| Resolution | 1/3 | 1/2 | 1/2 | 1/2 |
| Shown within / hulls searched within, m | 1500 / 250 | 2500 / 400 | 4000 / 600 | 6000 / 900 |
| Video memory without what depends on the size of the picture (calculated) | 15 MB | 24 MB | 78 MB | 174 MB |

When one is reached:

- **Clouds.** A blast within 0.7 sizes of a cloud whose last blast is less than 2 s old joins it, unless it is much larger. Otherwise it takes a free slot of its class, then a smaller class, then it joins an older cloud there, then it takes the slot of the cloud worth least (size on screen times what is left of its life), if the blast is worth more. Otherwise it gets sparks only.
- **Cells.** Clouds take turns by size on screen times time since their last build. Young ones come first. Old smoke may wait several pictures. No cloud may starve.
- **Ray steps.** Steps of all clouds shrink together, never below 8, and that floor wins over the budget. Counted worst case, 11 clouds across a 2560 x 1440 picture: Low 10 M, Medium 22 M, High 26 M, Ultra 62 M.
- **Parcels, sparks, emitters.** Counts are scaled before the ring runs over what is still visible. `Stage.Dropped` counts refusals and the overlay shows it.

Targets at High, 1440p, RTX 4070 Ti SUPER: under 1 ms GPU in a typical fight, under 0.2 ms CPU. See "Measured and not" for how far it is from that.

## Explosions of the game (4.4.5.1)

- All go through `ExplosionVisualiser._instance`. We put a subclass there that is made at run time and calls us, then the object that was there before. This works in the game (4.4.5.1).
- The game shows at most 5 in 0.5 s. We see all of them, before that limit.
- Requests come on the main thread, several per frame, often before the damage is known. Only take a note there.
- Pictures of ammunition and fuel blocks ask for size 2 to 6 whatever burned. The true size is in `ExplosionRegulator.Forces` for one physics step (host only). `Stage.Grow` takes it. This is the magazine blast that players look forward to.
- The nuclear blast uses a prefab of its own (`R_MuzzleFlashExplosion.NuclearExplosion`).
- A killed block stays in the grid with `IsAlive` false. That is how a hole is known. `AllBasicsRestricted.Dead` lists them in order.
- Left alone: muzzle flashes, EMP, plasma, lasers, block smash, impacts, shell splashes, the flames of jets and missiles.
- The game's second cameras show no blasts while the mod is on.

### Vents

`VentFinder` floods from the blast through cells without a whole block, and joins the faces where it gets out into vents.

- A cell is outside when 3 of its 6 axes are clear. Blocks that this blast broke count as whole here, or a cell between two fresh holes would be "outside" and both holes one. When up and one side are clear and another ray goes further than we look, as along the deck of a long ship, it is outside too.
- Otherwise a ray that ends at its length limit counts as blocked, or a long hold looks like open air. But in the middle of a ship 64 m wide nearly every ray ends that way, and no breach there was ever found. So when the rays that got lost would decide it (clear and lost together make 3), they are followed to the edge of the craft, up to 200 m. Each only once. In a hold there are only two of them.
- A hole over the edge of the deck becomes two vents, one up and one sideways, when each has at least 3 m² and a quarter of the larger, and their middles are over 2.2 m apart. A hole in a slope of steps stays one.
- The search finds the hull sealed and nothing breaks any more, 0.12 s after the blast at the earliest and 0.5 s at the latest, or 1 s if the search had to wait its turn: a blast of 8 m or more, a magazine or fuel presses through the joints. `Seams` goes straight out from it, up, to four sides and halfway between, and takes the two places above water where the skin is nearest and thinnest, no further away than the blast is large, and 16 m at most. The ways halfway up are for magazines below the waterline, where every level way ends in the sea. They are vents of 1.2 m² with nothing torn, which makes long, thin, sooty jets. Without them an ammunition explosion of 15 m in an armoured hull showed nothing at all.
- A blast in a closed room gets 0.6 ms a frame for its first 0.25 s, so that the fire comes out with the pieces, and blocks that die while the cells are still being read are part of the first answer.
- Otherwise the budget is 0.15 ms a frame for all blasts together. None for blasts below 4 m or beyond `HullRange`. After 800 cells the flood only finishes what it has reached and follows holes, up to 3000.

## Beside ftd-water-realism

| Rule | Because |
| --- | --- |
| Draw at `AfterForwardAlpha`, main camera only | Before it, stock sea, haze and clouds would cover us |
| Our buffer is put last there before every picture | ftd-water-realism learns the sky at the same event and would learn our smoke. Most of all from its first 16 pictures. Counting the buffers is not enough: when it starts anew within one frame, their number stays the same |
| Set `forceIntoRenderTexture`, never put it back | ftd-water-realism puts back what it found, perhaps false, while we still draw |
| Own copies of colour and depth. That of the depth without any sea is made earlier, at `AfterForwardOpaque` | Its copies may be stale |
| Our copies are made anew when size or format change | A copy between unlike textures does nothing and says nothing |
| Compare with the depth that is bound | It holds hulls and both kinds of sea. `_CameraDepthTexture` probably does not |
| Own pipeline state; `Unbind` before `End` | It remembers its last targets. A texture still bound as one reads as zero |
| No device context on the main thread, not even in a constructor | With a window the game renders on another thread |
| Pieces are on layer 27 and drawn for the main camera only | Its camera above the deck looks at layer 31, and must not take our pieces for the deck |
| Lamps are point lights | It takes the brightest directional light for the sun |
| Never touch waves, the sea's meshes or its shader globals | Physics reads the first, ftd-water-realism hides the second |
| Spray and drops land on the game's own waves, worked out with its formula (`SwellShape`, `SeaAt`). Every 60 pictures one place is compared with the game; if it does not fit, the sea counts as flat | Both seas are drawn with these waves. A question to the game costs 3.5 us, and storm waves would need one every 3 m |
| Marks on the sea are drawn, not simulated | Works on both seas. `FtdExplosionRealism.Api` tells other mods of each blast, should they want to answer |

Accepted: our smoke covers glass, clouds and other particles that are nearer. The far sea has no depth, so a distant cloud is cut at sea level.

Keys: Ctrl+Home on and off, Ctrl+Shift+Home quality, Shift+Home figures. The game uses every F key but F8. `Key` in `ftd-explosion-realism.json` changes it.

## Files

| Folder | What |
| --- | --- |
| `src/Core` | `Blast`, `Limits`, `Maths`, `VentFinder`, `Crew` (helper threads). `Pieces`, `PieceShapes`, `PieceTypes`, `PieceWriter`. No Unity types |
| `src/Gpu` | `Stage` (what lives) and `Stage.Effects` (waves, water, trails), `Stage.Pieces` (smoke and splashes of pieces), `Swell` (the waves of the sea), `Stage.Scale` (how large a blast is shown), `Stage.Fires` and `Stage.Plumes` with their halves of `BlastGpu`, `BlastGpu` and `BlastGpu.Effects` (passes), `Inputs` (twin of `Common.hlsli`), `D3D11`, `GpuClock`. No Unity types |
| `src/Shaders` | `Parcels`, `Clouds`, `Grid` for gas. `Wisps`, `List`, `Sparks`, `Waves`, `Sea`, `Glare`, `Effects` for the rest. `Fires`, `Plumes`. `Common` for all |
| `src/Game` | `Plugin`, `Settings`, `SettingsTab`, `Overlay`, `Api`. `ExplosionHook`, `NukeHook`, `BlastTracker` note blasts. `HullGrid`, `HullWatch`, `Surroundings` read the world. `DebrisTrails`, `LightPool`, `SmokeWatch` (who smokes), `FireWatch` (what burns). `PieceDirector`, `PieceWatch`, `PieceMesh` for broken blocks. `Director` runs it, `GpuHost` meets the render thread |
| `tests`, `tools` | See below |

`bin`, `obj` and `build` are shared, so two people who work at once need a copy each.

## Tests

- **`tests`** run the real GPU code on the processor (WARP). Layout twins, atlas places, ceilings, finite numbers in linear light, nothing left at the end, picture untouched when nothing lives, a new size or format of the picture, eight pictures in turn, nothing left when the start fails half way, origin shift, no allocation, vents of known hulls, a hundred blasts a second, pieces, plumes, fires that last, foam that stays off decks and whole on steep waves, spray and drops that meet high waves. `Build.ps1 -OnCard` runs them on the graphics card as well.
- **`tools/Lab`** saves strips over time: `air`, `big`, `breach`, `sea`, `deep`, `volley`, `fight`, `barrage`, `deck`, `magazine`, `sealed`, `land`, `night`, `inside`, fires `burning`, `blaze`, `burningnight`, `ember`, smoke `funnel`, `generator`, `jet`, `salvo`, and `pieces`. Options for quality, sun, distance, `storm=3` for the waves of a storm and `flip=1`, the upside-down matrix of the game.
- **`tools/Probe`** starts a hidden copy of the game with a throwaway player folder. `-Options` works every control of our tab in the game's options, looks at what reaches the running mod and at the file, and takes pictures of the tab. Only when nobody plays and no other test uses the card. `-Smoke` films engines and a missile salvo with the game's smoke and with ours, checks that the game's comes back, and times it. `-Fire` does the same with a burning ship, and sets off a blast in its hull. `-Sunny` films blasts under a clear sky, one of them in high waves.

### Measured and not

In hidden copies of the game (4.4.5.1, one ship of 8531 blocks, for the salvo the stock Lamprey, RTX 4070 Ti SUPER, Ryzen 9 7950X, 2560x1440, High), started by `tools/Probe`, with ftd-water-realism loaded unless it says alone.

**Seen working:** the hook, all four qualities, on and off, the pause, a shift of the origin, the camera inside smoke, blasts in the air and on the sea, fire that leaves the breach 0.08 s after the blast together with the pieces, a magazine below the waterline that presses through the deck, plates that are shot off, and burned wood that chars and crumbles.

Also a salvo of missiles, jets, an engine and smoke generators (the stock Lamprey), a pause and a shift of the origin while they smoke, the game's own smoke back at once when ours goes, and foam that stays off a deck lying in the sea. A burning ship, alone and with water: the same checks, and a blast in the hull beside the fires that still leaves through the breach.

**Times** by the mod's own clocks, in ms. The card was at most 2 % busy before each run, and 6 % before the runs "with water" and of the salvo, which are a newer build. "Alone" is an older one, without fires and plumes, except for the salvo and the burning ship. The look of sea and spray has changed since all of these runs.

| Scene | Card, alone | Card, with water | Main thread |
| --- | --- | --- | --- |
| Nothing going on | 0 | 0 when no smoke is in view | 0.01 to 0.07 |
| One blast of 12 m | 0.60 to 0.66 | 0.73 to 0.82 | 0.05 to 0.07 |
| 5 blasts of 6 m a second, 15 clouds | 1.3 | 1.3 to 1.4 | 0.07 to 0.09 |
| 5 blasts of 14 m a second, 11 to 14 clouds | 2.5 to 2.8 | 2.6 to 2.7 | 0.10 |
| Hits on a ship, 23 to 50 pieces | 0.9 to 1.0 | 0.9 to 1.1 | 0.19 to 0.33 |
| 90 blocks at once, about 200 pieces | 0.2 | 0.3 | 0.34 to 0.74 |
| Engines and a salvo, 12 to 19 plumes | 0.42 to 0.48 | not measured | 0.13 to 0.22 |
| A burning ship, 6 to 12 fires, with its pieces | 1.2 to 2.4 | 1.4 to 1.6 | 0.3 to 1.0 |

A fight misses the aim of 1 ms on the card, and many pieces miss the one of 0.2 ms on the processor. In whole frames the mod added about 1 ms in a fight, 2 ms in the heavy one, up to 1.8 ms with hits on the ship, about half a millisecond with the salvo, and 1 to 5 ms with a burning ship, most of it right after a blast in its hull. The lamps are not what costs there: without them it was no faster. Two turns of the same scene differed by up to 4 ms, and by 7 ms with 90 blocks at once, so take these as rough.

**Not known yet**

- Multiplayer.
- Other graphics cards, and a window instead of a hidden copy.
- A blast far below the deck, further from the skin than it is large or than 16 m, shows nothing. The game's own shows nothing there either.

## Lessons

ftd-water-realism's lessons hold here too. New ones:

- **Tell the sea from what floats on it.** Foam went onto everything flat near sea level, so it lay on the deck of every sinking ship. `KeepSolid` now copies the depth of hulls and land before any sea is drawn, and `SeaPixel` leaves alone what was solid already.
- **One distance is not enough for a wide piece of smoke.** Plumes were compared with a cloud once per piece, by their mean distance, and that jumped by metres between neighbouring rays with 3 steps. Where a plume went through a blast it had round holes with hard, speckled edges.
- **Hang the noise by the speed the smoke ends up with.** Gas leaves a generator at 11 m/s and drifts at 3. Hung by the speed at the opening, its lumps were pressed flat as it braked and showed as upright stripes.
- **Fill new memory with rubbish in tests.** A fresh texture usually holds zeros, so reading it too early shows once in many runs. `GpuDevice.Litter` makes it show every time, in buffers and flat textures but not in volumes. It found that the tests' own backdrop never set its alpha.
- **Winding differs.** The game's matrix for drawing into a texture is upside down, the lab's is not, so culling by winding shows the wrong side in one of them. `BoxVertex` works out the far sides itself.
- **Added alpha is not covering alpha.** ftd-water-realism's blend state adds alpha. For smoke over smoke it must follow the colour's rule, or cover goes past 1 and smoke turns black. The device layer does this now.
- **Dim smoke slower than the straight ray says.** One exponential makes every thick cloud black inside. Light turns many times in smoke, so `MarchPixel` adds a slow part for sun and sky, and `Shade` one for lamps.
- **Average the grain where it is made.** Rays start in a 3 x 3 pattern. Enlarged first, it shows as a checker at fire edges. `Calm` averages it at the low resolution, among pixels of like brightness.
- **Water is not white smoke.** It needs weight, little swelling and bright creases, and it puts fire out. Swelling like gas gave the column a square top. Round noise makes it cotton: its noise is drawn out in strands from a point below the surface and runs along them, its edges are soft, little of it goes high, and what falls back into the sea is gone.
- **Neighbours in a ribbon must agree.** Light, heat and thickness at a joint come from the point both pieces share, and no point dies before the rest. Otherwise straight edges hang in the air. A pressure wave pushes a ribbon only gently, or it breaks into a zigzag. Where its points bunch, at the foot and along the line of sight, it has to fade over its own width, or it ends in a straight cut or a bright bar.
- **Lamps shine through walls.** The pooled lights throw no shadow, so a blast that is shut in gets a short reach until a vent opens.
- **Kicked dust needs a picture.** It is born where the wave passes on screen, so waves of frames without a picture leave none.
- **Glow follows the creases, not the lumps.** With the noise the same way round all the time, a cooling fire breaks into equal bright discs.
- **A slope from one triangle is no slope of the sea.** Neighbouring pixels give the slope of a single triangle of its mesh. Light and foam that follow it break up along the triangles as soon as there are waves. It is taken over about 3 m now, and what is sea is told by the depth of all that is solid, not by how level it lies.
- **A shifted look at the picture must land on the same thing.** The ring wave shows the sea a little further on. Behind a crest that was the sky, and at the edge of the picture it was the last row over and over, which looks like stripes. It is now taken only from sea near by, and the edge mirrors.
- **The sea is not a plane.** Each cloud had one height for the water below it. In 9 m waves a splash on a crest kept a flat underside over the trough, 2 to 4 m up in the air. Now every parcel meets the wave that is below it. Spray near the water goes up and down with it, spray high above does not (`Ride`). Ribbons only start and land on the wave: their points would each go their own way.
- **White must stay below white.** The game adds contrast to the finished picture, which the lab does not. Spray that is bright but still has shape in the lab is a flat white patch in the game, worst under a clear sky and beside a fire. So white water takes less of the sun and the sky than it should, and the light of a fire on it has a ceiling. Judge it in the game with `Probe.ps1 -Sunny`: the other scenes are filmed under clouds, where the sun has a fifth of its strength.
- **The weather of a scene has to be fixed.** The game goes back to the weather of the area every frame unless the player's options fix one.
- **A light must end with its fire.** Lamps that died after a third of a second left the ship black beside a burning hole.
- **Pictures take turns.** The game uses eight, so what is read from a `Picture` before it is filled is eight pictures old, and nothing the first time. Lab and tests used one and never saw it.
- **Judge a fight, not a blast.** Every blast looked right alone, and thirty of them hid the ship. The scene `barrage` shows both, and the magazine in it has to stand out.
- **A small cloud is not a small copy of a large one.** It rises and spreads up to twice as far for its size, and close by a cloud covers more than its middle tells. `Budget` guessed both too low, so many small clouds cost half as much again as they were allowed.
- **Rebuild by hash.** Copied files carry old times, and shaders were skipped. The compiler compares contents now, also those of files that a shader includes from another folder, as the lab's do.
