# Pieces

A block that dies in From the Depths turns into one whole block that drops. Here it goes to pieces instead. Near a blast it shatters and flies out through the breach. In a fire it chars, sags and crumbles.

This is a part of ftd-explosion-realism. DESIGN.md holds for it too. Everything below was read from the game's code (IL), its data files and its compiled shaders. It has run in the game since, see "Measured and not" in DESIGN.md. The processor times below were measured outside the game; everything about the graphics card is an estimate.

## Rules

1. **Nothing feels a piece.** Pieces feel gravity, air, wind, sea, land, craft and blasts. They never push, slow or damage anything, and send nothing.
2. **One write to the game.** `SingleBlockDamage.Deactivate`, on the game's own loose piece of a block we have broken. The game calls the same method itself after 10 to 15 s. It touches that one pooled object only: no craft, no network. So there is nothing to put back.
3. **First ours, then theirs.** The game's piece goes only after `Pieces.Break` returned more than 0. A block we refuse keeps it.
4. **Every cost has a ceiling.** `PieceLimits` holds them. Memory is made at the start. A frame allocates nothing. `Crew` shares moving and writing between the main thread and up to 3 helpers, while the main thread waits: so the block grids of the game, which only it changes, stand still. The shares do not depend on how many threads there are, and neither does the result. Dropping and splitting touch other pieces and are done afterwards. The shapes take about 150 ms to make, so another thread does it once; until then blocks keep the game's piece.
5. **No piece, no cost.** With `Count` 0 there is no step, no mesh and no draw. Only the length of the list of dead blocks is looked at, once per hull and frame.
6. **Fail to stock, alone.** A fault ends the pieces. The blasts go on.
7. **Host or client, the same look.** Two machines need not agree piece by piece.

## From a dead block to the ground

| Step | Where | What happens |
| --- | --- | --- |
| Blowing | `Stage.Blowing` | Blasts of the last 0.6 s and their openings, in world axes |
| Look | `PieceWatch` | New entries of `Dead` on hulls in range. Match the game's piece. Settle the fate |
| Break | `Pieces` | Take a cut that suits matter, fate and size, stretch it to the block's box, give each part its speed |
| Take | `PieceWatch` | The game's piece goes back to its pool |
| Step | `Pieces` | Fixed steps of 1/60 s. Contacts, sea, land, rest, fade. Notes what it did as `PieceEvent` |
| Show | `Stage.Show` | Smoke, embers, ash, dust and splashes |
| Write, draw | `PieceWriter`, `PieceMesh` | One mesh, the game's own shaders |

All of it runs in LateUpdate, after `BlastTracker.Step` and before `DebrisTrails.Step` and `Stage.Step`.

## What killed it

The game has no public record of that. This is what there is:

| Way to go | Dead list | Game's piece | How it is told |
| --- | --- | --- | --- |
| Blast | yes | yes | A blast younger than 0.6 s reaches it: distance to the box < size + 1 m. Host and client alike |
| Dies with an explosion of its own (ammunition, fuel) | yes | **no** | `item.ExtraSettings.ExplosionOnDeath` is not 0 and a blast reaches it: Blown. Without a blast it was an undo and is left alone |
| Fire | yes | yes | Host: `Block.FireDamageFraction` ≥ 0.35 and `LastFireIteration` was ever set. Client: see below |
| Laser | yes | yes | Host: `FireDamageFraction` ≥ 0.35 and no fire ever touched it. It counts for lasers too. Client: not told, so Struck |
| Shell, ram, anything else | yes | yes | What is left: Struck |
| Cut off, one or two blocks | yes | yes | Host: `CurrentHealth` > 0. Left to the game |
| Cut off, a larger group | yes | host no, client **yes** | Host: health > 0. Client: a young `Debris` holds the same cell (`Damage.BlockLocalPosition` and `item`). Left to the game |
| Undo, refit | yes | no | No piece and no explosion of its own: skip |
| Scrapped | yes | yes | Health is set to 0 on both. Struck |
| Built away | no | no | Never seen |

- **A blast wins over fire, fire over laser.**
- **Fire on the host.** A `Fire` lists its cells in `BurningCells`, but a worker thread changes it, and the cell is gone when the block is. The two public numbers on the block are safer.
- **Fire on a client.** A client has no `Fire` objects at all. It has flames: `DistributedFireManager.Instance`, private `_parents`, public `Transform`, private `_timeDictionary` from cell to the time of its last flame. A flame of one of the block's cells within 5 s means Burned. `PieceWatch` reads it by reflection, on a client only, because on the host a worker writes it. (`FireWatch` reads `_parents` on the host too, under the game's own lock.)
- **Health on a client says nothing.** It is not lowered there.
- **Order.** On the host the blast is known first. On a client it may be the other way round, so a block without a fate waits: 0.045 s on the host, 0.1 s on a client. Until then the game's piece is on the screen.

## The game's piece

`SingleBlockDamage`: a pool of 200, layer 27, one renderer, one box, one rigid body. Layer 27 meets only the player, land and itself, never a craft. It starts at rest in the world even if the ship moves at 30 m/s, and it is nearly black, because the game multiplies its paint by the health that is left. Both are reasons to replace it.

Matching: a slot is new if it is active, its private `_activationTime` is not older than the game's clock at the last look, and that start was not seen in this slot before. The clock moves only with the physics while blocks also die in between, so equal times can be new. It belongs to a dead block with the same `item` and the nearest place. Two of the same kind may be swapped, which nobody can see. Without `_activationTime` in some later version, going from inactive to active is the sign.

**Deactivate or hide?** Hiding the renderer works too, but leaves a body and a box in the physics, keeps a slot taken, and would have to be undone. Deactivate leaves nothing behind and frees the pool, which otherwise runs dry in a large blast.

**Debris** (larger groups that come loose) stays as it is. It has the craft's speed, the true blocks and its own physics. `DebrisTrails` goes on following it.

## Cutting

`PieceShapes` makes all shapes once at the start, from fixed seeds. A block takes one cut and stretches it to its box. Stretched shapes stay closed, so nothing is cut while the game runs.

| Matter | Shape | Blown | Struck |
| --- | --- | --- | --- |
| Metal, alloy | Bent plates with a torn edge, one in four a thick lump | 3.5 to 9, heavy | 3.5 |
| Wood | Long splinters along the longest side | 6 to 12 | 5 |
| Stone | Many-sided rubble, one in three small | 5 to 12, dust | 5, dust |
| Glass | Thin flat shards | 4 to 8, glitter | 4 |
| Rubber | Round lumps, bounce | 2 to 4 | 2 |
| Anything, burnt | Small brittle crumbs | Burned: 7 | |
| Anything, cut by a laser | As the matter | Cut: 3 | |

- Parts per block = the table's range, by closeness to the blast (`1 - distance / size`), times volume^0.3 (at most 2), times `Amount`, times how empty the pool is, at least 2 and at most `PerBlock`. Close means many, small and fast. Far means few, large and slow.
- `Fill` of a slope: parts are left out until the volume fits.
- Long beams are cut across first, so that no part is longer than 3.3 times its width, except splinters.
- Volume kept: wood at least 80 %, stone, rubber and burnt crumbs 85 %, metal at least 25 % and mostly more, because full plates look like bricks. The rest of glass shows as glitter.

## How they move

A rigid body with a place, a speed, a spin and a rotation. Weight is density times volume, inertia that of its box. Density: metal 7.8, alloy 2.7, wood 0.55, rubber 0.85, others 2.4, burnt a third of it. Eight points at most can touch, and the four that lead the way are tested.

**At birth, Blown.** Speed of the craft at that place (`v + w x r`, about the centre of mass), plus the blast:

- `push = 72 m/s * sqrt(size / 10) * max(1 - d / size, 0.12)^1.2 * light`, where `light` is 0.5 to 1.4: thin and light parts go faster. Then times 0.5 to 2.5, in which most get little and a few much: those outrun the fire, the rest come out below and behind it. From 2.5 to 90 m/s. A deep blast gives 0.35 of it. A block that went up by itself gets 14 m/s.
- Direction: away from the blast. In a blast that is shut in, up to three quarters of it turns towards the nearest opening, the more the closer it is. Each part keeps to its own place in the opening. If all aimed at its middle they would fly as one swarm.
- A tenth to nearly a half of it random. Spin at most 25 rad/s.

**In the jet.** Openings are often known only a few steps after the blocks died. So every opening goes on blowing for 0.4 s: gas at `70 m/s * exp(-age / 0.2)`, slower with distance, in a cone of 25 degrees. A piece in it is dragged along by its area. That is what throws pieces out through the breach.

**In the air.** Gravity, drag by speed squared against the wind, damped spin. Light and flat ones flutter.

**Burned.** No push at all.

1. *Hangs* for 0.15 to 1 s, riding on the craft, and sinks by up to 15 cm. Lower parts let go first.
2. *Falls* with a sideways speed under 0.6 m/s, for its first seconds in the lee of its craft. It lands in a heap, at most 0.7 m/s aside.
3. *Crumbles*: `Scale` goes down to 0.3 by 0.13 to 0.31 a second, by 0.6 of that at rest, and by 15 % at each hard hit. A hard hit also breaks it into up to two more crumbs, twice at most.
4. *Sheds* ash and embers into the wind, and a thin line of smoke.

**Cut.** Two or three large parts, no push, bright edges. **Struck.** 1 to 8 m/s apart from each other, no smoke.

**Contacts.** A point is turned into the axes of the craft and its cell read. In a whole block it is pushed out through the nearest open side, with friction and bounce (metal 0.25, stone 0.2, wood 0.3, glass 0.1, rubber 0.6), against the speed the craft has there. Blocks that died do not count, so the breach is open. A piece cannot hit a block it was born inside of until it has once been free. Fast ones test up to three points along their way as well: 90 m/s is 1.5 m in one step.

**Sea.** `OverSea` below 0: one splash by size and speed, then drag and lift by density. Wood and rubber float and rock, the rest sinks and fades 6 m below where it went in. What was under water when it broke makes no splash. **Land.** Height only. Both are asked for in turns, `Asks` per frame, those about to arrive first, and guessed on from the last answer in between.

**Rest.** Slower than 0.36 m/s for 0.4 s: it sleeps. On a craft it `Rides`: its place is kept in the axes of the craft and costs one multiplication. Twice a second one cell below it is read; if that block is gone, it wakes. A blast within reach wakes it.

**End.** Life is 6 to 13 s in the air and 8 to 20 s at rest, down to 0.4 of that when the pool is full and 0.4 again for burnt crumbs. Then it shrinks to nothing in 0.6 s. The material is opaque, so there is no fading out.

## Drawing

**One mesh, rebuilt each frame, drawn with the game's own `Blocks` shader.** It lights the piece like the hull, writes it into the G-buffer and casts its shadow into every light.

What the compiled shaders told:

- `TriplanarBlocks`, which most armour uses, takes its texture from the place in the axes of the *mesh*. In one shared mesh the texture would swim over every moving piece. `Blocks` takes a UV map, which sticks. So we make our own material from `Blocks` with the textures, numbers and `TextureScale` of the hull's material. Wood takes 0.25 repeats per metre instead, because its picture is a map of a 4 m beam. The textures are copied again every 2 s, because the game loads some late.
- UV = metres on the face, starting at the place the part had in the craft. So the pattern goes on where the hull's ends.
- Paint is the colour of the corner. Red, green, blue, and in alpha how much of it covers the texture. The lowest three bits of each are switches, so `PieceWriter.Paint` masks them.
- A corner with neither red nor paint is thrown away by the shader. There is always a little paint.
- `EmissiveOnly` sends `colour * alpha` into the light. So hot edges are a thin band of corners in the same mesh, from yellow through red to nothing. That is one more draw. The band is black where it is cold, so it has no width there: it tapers, breaks off, and gets thinner as the piece cools, and is left out below a heat of 0.23. Blue stays 0 in all its colours, or it reads as a switch.
- Pieces of less than about 5 pixels are drawn as plain lumps, without hot edges. When the mesh is full that limit goes up.

Paint comes from `block.MainConstruct.ColorsRestricted.GetColor(block.color)`. `Block.GetColor` is darkened by the health and gives black for a dead block. Broken faces show the bare texture. Charred is dark and dull, on broken faces as well.

Why not the others:

| Way | Verdict |
| --- | --- |
| `RenderMeshInstanced` | The shaders can do it, but paint is per corner, not per instance. One draw per shape, material and paint, with few of each |
| `RenderMeshIndirect`, or a shader of our own in Unity | Needs a compiled Unity shader. We have no way to make one |
| A renderer for each piece | What the game does. Hundreds of objects, matrices and shadow draws |
| Our own D3D11 pass into the G-buffer | Could be tested without the game, but has to copy the whole look, and throws no shadow. Kept in mind if this fails |

A corner has 28 bytes: place, normal and tangent as signed bytes, colour, UV as halves. High writes at most 30,000 of them, 0.8 MB.

`Look` is one of eight materials: metal, alloy, heavy armour, wood, stone, rubber, glass-like, and metal once more for machinery, with the block's own paint. Glass is drawn solid, pale and smooth: its shaders are not deferred as the rest is, and shards are too small to look through.

## With the Stage

| Deed | When | Becomes |
| --- | --- | --- |
| Smoke | Hot and fast, or burnt | Wisps along the way it went |
| Embers | Hot at birth, burnt and moving | A few embers in the wind |
| Ash | Burnt and crumbling | Grey grit, slow, carried by the wind |
| Dust | A block of stone or glass breaks; a piece of stone or a burnt crumb hits hard | A small puff |
| Splash | First touch of the sea | Drops and white wisps that lean the way it flew |

`Stage.Show` sorts by size on the screen and takes at most a quarter of the emitters of a picture. They hang on anchors without a grid, because a ship can burn without a blast and the dust of a real cloud is as pale as the hull. On waves that are known one such anchor does for all of the sea within 500 m. Elsewhere the surface differs from place to place: four are enough, after that the one that fits best is used rather than one that is in use. The large pieces come first; `DebrisTrails` keeps its own share.

## Ceilings

| | Low | Medium | High | Ultra |
| --- | --- | --- | --- | --- |
| Pieces | 96 | 256 | 600 | 1200 |
| Parts per block | 3 | 5 | 8 | 12 |
| Blocks broken per frame | 8 | 16 | 24 | 40 |
| Corners | 6,000 | 14,000 | 30,000 | 60,000 |
| Cells read per frame | 400 | 900 | 1800 | 3600 |
| Sea and land asked per frame | 8 | 16 | 24 | 40 |
| Range, m | 150 | 300 | 500 | 800 |
| Shadows within, m | none | 120 | 250 | 400 |

Draws: one per material in use and one for hot edges, at most 9, and again for each shadow cascade.

**When full.** A piece is worth `radius / distance to the eye`, halved at rest, times the life it has left. A new block may replace pieces worth less than half of its own; those shrink away in 0.1 s. If that is not enough, it gets fewer parts. With none it is refused and keeps the game's piece. A block smaller than 3 pixels is refused at once. Out of cell reads: the smallest pieces fly on without contacts for this frame.

**More deaths than a frame may break.** 128 wait, nearest and largest first, for at most 0.15 s. The rest keeps the game's piece.

**Measured** on the game's Mono outside the game, full pool, average per frame in ms. The game was running beside it, so they are rather high than low.

| | Low | Medium | High | Ultra |
| --- | --- | --- | --- | --- |
| Step: flying / all landing / most at rest | 0.03 / 0.07 / 0.02 | 0.09 / 0.19 / 0.07 | 0.22 / 0.48 / 0.17 | 0.53 / 1.06 / 0.31 |
| Mesh | 0.08 | 0.17 to 0.24 | 0.48 to 0.55 | 1.0 to 1.5 |
| Breaking one block | 0.009 | 0.011 | 0.013 | 0.013 |

**The aim was 0.3 ms on the processor for a full set at High. It takes 0.6 to 1.0 ms**, for the 10 s or so in which 600 pieces are alive. Medium takes 0.24 to 0.4 ms. The mesh is the larger share, and the first place to save: not writing pieces at rest again, or fewer corners from far. Upload, draws and the graphics card (aim 0.2 ms) are not measured.

Since then both are shared with up to three helper threads. Outside the game, on .NET 10, a full set at High went from 0.21 + 0.26 ms to 0.04 + 0.07 ms, with the same result bit for bit.

## Special moments

- **Pause.** 0 seconds: nothing moves, and the same mesh is drawn again. It is written anew only if the camera has moved over 10 m or the origin has shifted.
- **Origin shift.** World places are moved. What rides on a craft is not in world axes.
- **Turret.** A carrier like a craft, with the speed of its craft. The speed it turns with is left out at birth.
- **Craft gone.** `Leave`: what lay on it falls.
- **Map, no camera, battle left, other quality, off.** All pieces go at once.
- **Repair.** Pieces of the old block stay until their life is over.

## With other mods

- **ftd-water-realism.** Pieces are opaque and in the picture before any water is drawn. Nothing is asked of it. The sea height is the game's own.
- **Mods with blocks of their own.** Unknown material: metal or alloy, by armour class, with the block's paint.
- **A mod that changes the pool or `SingleBlockDamage`.** No match is found, so nothing is taken away. Then blocks with a piece of their own are left alone.

## Files

| File | Content |
| --- | --- |
| `Core/PieceTypes.cs` | Data, `PieceLimits`, rotation |
| `Core/PieceShapes.cs` | Shapes and cuts |
| `Core/Pieces.cs` | Break, step, contacts, rest, priorities |
| `Core/PieceWriter.cs` | The mesh, paint |
| `Core/Crew.cs` | Helper threads |
| `Gpu/Stage.Pieces.cs` | Blasts to pieces, pieces to smoke |
| `Game/PieceDirector.cs` | Order, carriers, faults, figures |
| `Game/PieceWatch.cs` | Who died of what, the game's piece |
| `Game/PieceMesh.cs` | Materials, upload, draw |
| `tests/PieceTests.cs`, `tools/Lab/PieceLab.cs` | Tests, scene `pieces` |

## Tests

On the processor, without the game: shapes are closed, face outwards and stay in their box; a cut keeps its volume; nothing passes through a deck at 90 m/s; a piece on a ship that sails and turns stays where it lies; burned pieces never move outwards faster than 1 m/s; the pool never overflows; no memory is made in a step; a shift changes no picture; the same seed gives the same result; what breaks under water makes no splash; in waves no puff loses its anchor; hot bands stay within their shape and taper; the time with a full pool.

In the game, when the user agrees: `Probe.ps1 -Pieces -Seconds 420`. It films `pieces-blown` and `pieces-cook-off` with and without ours, `pieces-shell`, `pieces-burned` and `pieces-crumble`, and times four hits with and without.

## Known limits

- A dry hold below the waterline counts as sea: pieces that fall into it splash and float.
- The turning of a turret is not added to its pieces at birth.
- In multiplayer the game uses only part of its pool. When that runs dry, some blocks die without any piece, as they do without the mod.
- The game's own piece may show for up to 0.05 s, on a client 0.1 s.
