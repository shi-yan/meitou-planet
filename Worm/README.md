# Gallowmaw for Meitou

Enable **Gallowmaw** in the Meitou launcher. For a separate install, extract `Gallowmaw.zip` into the game's `mods` directory.
`--mods-cfg Worm/Gallowmaw.cfg` from the project root loads just this mod over the base data. The bite uses Meitou's
[weapon classes](../docs/modding.md), so leave this mod disabled when running the original executable.

The Great Desert's roaming list includes a solitary Gallowmaw with weight 4. It patrols aggressively and scavenges corpses and loose food.
A debug session can place one with `spawn-at <x> <z> Gallowmaw --faction Gallowmaws` near the position from `observe --brief`.

## Mars landing demo

Run `./planet.sh --zeppelin --wildlife` from the repo root with the [surveyed crop](../docs/planet-gameplay.md#fly-the-route).
For Gallowmaws alone use `./planet.sh --zeppelin --gallowmaw`.
The temporary install uses the published mods and omits the Great Desert spawn entry. Use a fresh session.

For local builds only, set `MEITOU_PLANET_BUILD_MODS=1`. The build uses the SoftRim export in this folder when available
(requires `unzip`), otherwise the exported mesh, skeleton and textures in `mods/Gallowmaw`.
Building the mixed demo also needs Node.js, FFmpeg and the local `Stegodigrade/Stegodigrade.{mesh,skeleton,fbx}` exports.
The build extracts the embedded colour, normal and roughness maps from the Blender FBX and packs them for Meitou.
It generates a separate Stegodigrade data mod with its own faction, hull and gaits. Combat and loot use the worm's tuning.

[Landing.cs](Landing.cs) places the animals when a player comes within 3,000 units of the clearing on +X.
Each has a separate home range and starting age. The [growth system](../docs/game/animals.md#ageing) controls
the drawn size, medical size and stat multiplier. The demo keeps no encounter state across saves.

**Observed** in Vulkan landing rehearsals. `animalage --id <character>` reported Gallowmaws at ages 25, 100
and 150 and Stegodigrades at 55 and 100. Both use a scale range of 0.4 to 1. The three worms start at
55%, 100% and 130% of adult size, the two Stegodigrades at 73% and 100% on the other side of the clearing.

## Editing

- [Gallowmaw.cs](Gallowmaw.cs) defines the records, including anatomy, growth, damage, loot and encounter weight. Keep record IDs stable.
- [Grub.blend](Grub.blend) supplies the rig and six actions. [export_ogre.py](export_ogre.py) exports at 60 world units per Blender unit,
  with the walk advancing 12.09 world units per cycle at adult size. The exporter centers the body, lowers the soles 1.2 units and
  adds four pairs of support chains for Meitou's Full-body IK. Keep that setting on for terrain alignment.
- The exporter packs gloss into color alpha. It modulates the original roughness map with two scales of 3D noise and a belly-to-back gradient.
- Combat spacing uses a circular footprint. Tune its radius and mandible length together since both affect effective bite reach.
- After building Meitou, run `Worm/build.sh` with Blender 5 and FFmpeg on PATH, or set `BLENDER` to the Blender executable.
  Use `Worm/build.sh --data-only` for record changes. Both update `mods/Gallowmaw` and the zip.
