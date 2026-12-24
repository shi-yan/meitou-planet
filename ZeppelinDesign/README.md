# Two-seat zeppelin

**Verified** with Blender 5.3.1. Open Scout/Zeppelin.blend or regenerate Scout/ with
`blender -b --factory-startup -noaudio -P make.py` beside scout_assets.py. Rebuilding replaces all generated files there.
The deck view hides the envelope and stays. The root Zeppelin.blend is the untextured blockout.

**Verified** with Meitou.Data's OgreMeshReader and OgreMaterialLibrary. Four rigid meshes, 18,820 triangles, one 2048² diffuse atlas. Keep MeitouScout.material and MeitouScout.png with the meshes.
The four canvas panniers, rounded bow, sheet iron and bolted repairs are part of the gondola and hatch meshes. The package supplies art only.

**Verified** in Meitou's object shader (`Rendering/Frame/Shaders.cs`) and a headless Vulkan comparison.
Keep the atlas RGBA. The opaque material uses alpha for gloss. RGB-only exports give every surface full gloss.
Blender reads the packed alpha as inverse roughness.

**Observed** in the generator. Blender metres map to game coordinates as 10 × (X, Z, −Y).
The bow faces −X, the origin is at skid contact. pivots.json gives offsets in game units.
Rotate Hatch about local Y and Propeller about X before adding offsets and applying the craft pose.
PortForward, PortAft, StarboardForward and StarboardAft mark the cargo pick centres.
Pilot and Gunner mark foot positions. BowMount marks the top of the iron socket at the forward deck edge. The [code mod](../mods/Zeppelin/README.md) draws a separate turret building there.
