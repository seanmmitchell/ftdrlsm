# FtD Explosion Realism

An explosion mod for **From the Depths**. Large blasts blow out: fire, smoke and debris come through the holes they tear, and what a blast looks like depends on where it happens.

- **Blasts inside a hull come out of the hull.** The mod reads the blocks around the blast and finds the way out: the breach it just tore, an open hatch, a hole from an earlier hit. Fire and smoke shoot out there, in the direction of the opening, and stay with the ship as it moves and the turret as it turns. When nothing gives way, a large blast still forces thin jets of fire and smoke through the plating nearest to it. A small one, or one deep inside, stays hidden.
- **Destroyed blocks go to pieces.** Near a blast they shatter into chunks that suit their material, fly out through the breach, bounce, splash and sink. Blocks that a fire kills char, sag and crumble, with embers and ash.
- **What burns matters.** Shells are short and dark, flak is a puff in the air, and magazines and fuel tanks burst with the size the game really gave them instead of the small one it draws.
- **A long fight stays readable.** A shell is shown smaller than the radius of its damage, and smaller still while many go off around it. A magazine, fuel or a nuclear blast is always shown in full, so it stands out.
- **What is hit matters.** Metal, alloy, wood, stone, glass and earth throw different debris.
- **Sea and land answer.** Blasts at the surface throw up a column of water, blasts below it a white dome and a plume, and both leave rings and foam. Blasts on land throw up earth or sand.
- **Burning ships really burn.** Blocks that burn side by side make one fire, with tongues that lean in the wind, embers, light on the hull and heavy black smoke.
- **Smoke trails have body.** Missiles, jets, engines, smoke generators and steam vents leave plumes that swell, drift with the wind and shade themselves.
- **The smoke of a blast lives.** It is simulated on the graphics card, rolls, rises, drifts with the wind and is lit by the sun, the sky and the next explosion.
- **Fire lights the ships**, from the flash until it has burnt out. It uses real lights of the game.
- **The nuclear blast** is replaced too.

It never changes a fight. Damage, sound, the physics of craft and multiplayer stay the game's own, and other players do not need the mod. The pieces have physics of their own, but never hurt or push anything. It runs beside [ftd-water-realism](../ftd-water-realism), but does not need it.

## Build and install

Needs Windows, the .NET 10 SDK and your own copy of the game. The Unity editor is not needed. Close the game first.

```powershell
.\Build.ps1 -Install
```

To remove the mod, delete `Mods\ftd-explosion-realism` from the player folder (`%USERPROFILE%\AppData\LocalLow\Brilliant Skies\From_The_Depths`).

## Controls

| Keys | Action |
| --- | --- |
| Ctrl+Home | Mod on or off, for comparing with the game's explosions |
| Ctrl+Shift+Home | Next quality: Low, Medium, High, Ultra |
| Shift+Home | Show cost |

## Settings

In the game: **Options, tab Explosions**. Changes show at once and are saved when the options close. Only `Key` has to be changed in the file.

The file is `ftd-explosion-realism.json`. It appears beside the DLL after the first run. Changes made there by hand are read at the next start.

| Name | Meaning |
| --- | --- |
| `Enabled` | Mod on or off |
| `Quality` | `Low`, `Medium`, `High` or `Ultra` |
| `Amount` | Amount of blast smoke, debris and sparks, 0.25 to 2 |
| `Intensity` | How large blasts are shown, 0.25 to 1.5. Below 1 they also give less light. Damage stays the same |
| `Lights` | Fire lights hulls and land |
| `Pieces` | Destroyed blocks shatter or crumble. Off: the game's own single loose block |
| `Smoke` | Missiles, jets, engines, smoke generators and steam vents give off solid smoke. Off: the game's own |
| `Fires` | Burning blocks of ships show our flames and black smoke. Off: the game's own |
| `Key` | The key for the controls above, by Unity's name for it |

## Limits

- **Early version.** It was tested in hidden copies of the game on one PC, alone and together with `ftd-water-realism`. Not yet tried: multiplayer and other graphics cards. "Measured and not" in DESIGN.md has the times.
- Needs Direct3D 11 and was built for game version 4.4.5.1. Without them, after an error, or while switched off, the game's own explosions are back.
- On the map and in orthographic views the game shows its own explosions.
- Far away the game shows its own explosions: beyond 1.5 km at Low, 4 km at High. From about a sixth of that distance on the mod no longer looks into hulls.
- Far away, fuel engines and steam vents keep the game's own smoke, and so do those past the first 64 that smoke at once.
- Blasts under 4 m never look for a way out.
- The way out is looked for up to 12 m around the blast. In a very large hall the far end is not searched, so a hole there stays dark. The same goes for an old opening behind more than about 800 m³ of rooms.
- The true size of a magazine is known only where the damage is worked out. A player who joined another's game sees the size the game sends, which is smaller.
- If another mod replaces explosions too, both may be shown.

How it works, and how to test it without starting the game: [DESIGN.md](DESIGN.md). Other mods can read where blasts happen from `FtdExplosionRealism.Api`.
