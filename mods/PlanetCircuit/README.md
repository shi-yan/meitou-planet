# PlanetCircuit

Requires this checkout’s [planetary simulation](../../docs/planet.md), Linux, .NET 11, Python 3 and Vulkan.
Set `KENSHI_PATH` or use `meitou.local.json`. The launchers link the installation into a temporary folder
and enable only PlanetCircuit.

**Observed** in the launchers. These experiments use flat Meitou sessions. The engine’s
[single-world simulation](../../docs/planet.md#single-world-simulation) runs in the simulation tests.

## Choose the continents

Place one [Mars explorer](../../tools/MarsTerrain/README.md) export named `Mars-*.tif` at the repository root.
To select a different file or choose among several, run `MEITOU_MARS=/path/to/map.tif bash mods/PlanetCircuit/play.sh`.
The same selection applies to recordings. Without a file, the original six-copy demo remains available.

With a second map, +Y is Kenshi, +X is Mars and the other four faces are open sea. The crossing and replay sample
the original 16-bit Mars grid by tile. The globe uses a 2049² copy and elevation-based rust colours.
The causeway is a local terrain edit at the ocean boundary. The continental interiors are outside the playable patch.

**Observed** on Vulkan with a flooded Mars crop. At yaw 180°, pitch 59° and distance 1955 both landmasses were visible.
After returning to ground level the selected Wanderer walked across the causeway in both directions.

## Native faces

With the Release build, Node.js and a Mars explorer TIFF, run `bash mods/PlanetCircuit/hybrid.sh` for Mars.
Use `bash mods/PlanetCircuit/face.sh kenshi` for home. The six selectors are `kenshi` (+Y), `mars` (+X),
`-x`, `-y`, `+z` and `-z`. The last four use sparse zero-height TIFFs.

Each invocation runs an independent Meitou process. The native X/Z grid covers a full face.
Launch another face in a separate terminal to simulate both. Clocks, character IDs, AI, saves and multiplayer
sessions are independent. There is no automatic travel or transfer of squads between processes.
The console command `planet-location` reports the selected character's face, local id, zone and coordinates.
Profiles live under `Meitou-PlanetCircuit-Faces/<Mars TIFF digest>/<face>` in the user data folder.
A lock allows one writer per profile. The generated mod version identifies the face, terrain and climate inputs.

Mars streams climate and grass overlays around all players. Heights, pathfinding and collision use the native TIFF
across the face. Non-home worlds omit Kenshi's placed towns, roads, features and cached navigation tiles.
Area rules and wild populations still use Kenshi's area map. The original installation stays untouched.

## Shared campaign

With the native face prerequisites and Python 3.11+, run these commands from the repository root.
Wait for each command to print its receipt before playing. Use a second terminal for travel if needed.

```sh
campaign=mods/PlanetCircuit/coordinator/campaign.py
python3 "$campaign" start mars
python3 "$campaign" travel kenshi
python3 "$campaign" status
python3 "$campaign" travel mars
python3 "$campaign" park
python3 "$campaign" resume
```

**Verified** by `PlanetTransferTests` and `python3 -B -m unittest discover -s mods/PlanetCircuit/coordinator`.
One party travels together. Each face retains its world and last landing point. The active party supplies
the calendar, funds and character records. Inactive worlds do not tick. Travel launches a new process.
This mode is for a fixed single-player roster. Clan saves, combat, incapacitated and carried actors cannot travel.

Use `park` before closing. `resume` restores the last committed checkpoint, discarding later unsaved progress.
If a transfer fails, close any remaining campaign window before resuming. Check `status` for the owner and
running faces. Pass `--revision N` from status to reject outdated requests. Avoid manual loads in managed sessions.
The coordinator retains checkpoint folders and logs in `Meitou-PlanetCircuit-Campaigns/<TIFF digest>`
under the user data folder. Set `MEITOU_CAMPAIGN` to a new private directory for a separate campaign.
Keep space for both terrain caches and the growing save history.

## Local multiplayer

Use the native face prerequisites and Python 3.11+. From the repository root start the controller in one
terminal. Wait for “Planet ready”, then run each join command in its own terminal.

```sh
python3 mods/PlanetCircuit/coordinator/multiplayer.py serve mars:Ada kenshi:Bo
python3 mods/PlanetCircuit/coordinator/multiplayer.py join Ada
python3 mods/PlanetCircuit/coordinator/multiplayer.py join Bo
```

**Observed** with two Vulkan clients. Each player has a separate Meitou profile and clan. Both worlds
keep running even when empty. The controller owns speed and corrects clock drift. A player stays on their
assigned continent. This is a local two-server campaign, separate from single-player travel. It uses four
loopback TCP ports from 27341 (`serve --port N` changes the base) and never lists the servers publicly.

Use the same script with `status` for live connections, clocks and the last saved roster, `save` to request
a paired checkpoint, or `stop` to save and shut down. Ctrl+C in the server terminal also requests a save
and shutdown. Wait for the controller to exit. Run `serve` again to resume, optionally adding more players.
Checkpoints accumulate every ten minutes and at shutdown. Keep the profile directory private, including
the player keys. It defaults to `Meitou-PlanetCircuit-Servers/<TIFF digest>` in the user data folder,
overridden with `MEITOU_PLANET_SERVER`. [World and save rules](../../docs/planet.md#simultaneous-multiplayer).

## Legacy hybrid Mars landing

Run `bash mods/PlanetCircuit/hybrid.sh --legacy` to reopen the fixed-coordinate scenario.
This starts a new Wanderer game in the separate `Meitou-PlanetCircuit-Mars` profile.
The simulation installs two [permanent landing areas](../../docs/planet.md#legacy-simultaneous-regions) when the crop has a
second suitable site at least 320 climate cells away. Otherwise only the first is installed.
Each region has its own terrain, climate layers, vegetation and patrol. The native centres are
(126720, 94464) and (126720, −94464). These reservations replace the corresponding offshore areas of Kenshi.
The atlas is derived from the launcher's site list. Use the same crop and site list for the lifetime of the world.

New hybrid worlds stream adjacent zones around player characters, including those off camera.
Walk east from the first landing past X = 133632 to cross into a generated tile on the tested Mars crop.
The simulation installs one zone per update. Each has its own terrain, biome masks and vegetation.
Original Kenshi land, occupants, structures and external terrain or map edits block expansion.
Empty extensions beyond two zones of all players return to Kenshi. The original landing blocks stay pinned.
Streaming stops at the native grid edge, the Mars face edge or the separation limit between anchors.
Old tapered landing saves retain their fixed footprint.

The launcher searches for level ground with a mix of grassland and woodland around the start, without favouring straight borders.
Scroll out to see the six climate classes on +X. The crossing launcher still uses the original rust palette.

[Climate generation](../../tools/MarsTerrain/climate.cjs) uses a west wind with ±30° spread and 0.5 uplift.
Five scales of seeded noise bend the 196 Voronoi regions on the 1024² biome grid. Elevation and water stay fixed.
Wetness combines 72% regional mean with 28% local wetness and a small variation before applying height bands.
On the ground a 5×5 sample kernel blends in the strongest neighbouring biome while keeping the central biome dominant.
Orbital colours show these classes. Ground patches map arid, steppe, grassland, woodland, highland and summit
to Desert, Skinner's Roam, Okran's Pride, ForestLand, DesertMountains and Ashlands respectively.
The trial retains local weather regions and population rules. Weather starts calm.

The launcher saves continuous moisture alongside the biome grid in a temporary `.wet` file.
[Vegetation](Vegetation.cs) routes runoff downhill across the nine zones and combines it with moisture,
slope, altitude and noise to paint two grass channels and exposed soil. Road coverage is zero.
The mod uses the Mars surface as the baseline for Meitou's [foliage placement](../../docs/formats/foliage.md)
and navigation obstacles in these zones. Later ground edits still move the roots.

**Observed** by counting RGBA samples in the original `new_overlay.7.6.png` over the landing's nine zones (58–60, 51–53).
36,811 of 147,456 pixels have nonzero R, none have nonzero G and 2,625 exceed the [grass-area threshold](../../docs/formats/foliage.md#mesh-placement).
**Observed** at the grassland–woodland landing on Vulkan with generated paint. The same counts were
124,300, 55,999 and 54,275. The Wanderer reached the two Tech Hunters through the trees.

**Observed** on Vulkan. The Wanderer walked east across a biome boundary on a flooded Mars crop.
`ground-at` reported 0x786455 to the west and 0x82A064 to the east, matching Okran's Pride and ForestLand in the base BIOMES records.

**Observed** in one Vulkan session with two Mars regions. Three controllable characters at the Kenshi
origin and the two landings each finished independent movement orders within 1.1 units of their targets.
Both Mars characters returned to their starts while off camera. Both regions spawned their own patrol.

## Play the crossing

From the repository root run

```sh
"${DOTNET_ROOT:-$HOME/.dotnet}/dotnet" build src/Meitou.Game -c Release
bash mods/PlanetCircuit/play.sh
```

The Wanderer starts on +Y. Right-click the path east toward the two Tech Hunters on +X. Turn back by right-clicking west.
A notification marks each crossing. The launcher keeps a separate profile in `$XDG_DATA_HOME/Meitou-PlanetCircuit`
(default `~/.local/share/Meitou-PlanetCircuit`). Use a new game for this scenario.

Scroll out past distance 1100 to see the planet. Scroll back in to issue ground orders. The full globe is visible at 2000.
The camera stays anchored to the local map. The overview shows terrain on six faces, with simplified water and no local
characters, objects, foliage or shadows. Both play and recording use Harmony hooks tied to this renderer version.

**Observed** on Vulkan. The simulation tick advanced in orbit. A terrain right-click there left the Wanderer in place.
After zooming in, the same selected character crossed to +X and back to +Y by right-click.

**Observed** in a Vulkan new game with `MEITOU_CROSSING=1`. The two shores are sampled on a common tangent plane in one
4608-unit offshore zone. A raised causeway joins the submerged edges. Meitou uses the resulting terrain patch for rendering,
picking and navigation. The same player ID crossed both ways by right-click. Two Drifters spawned using the native debug
squad command after the path became walkable. A move order to their leader brought the follower across under its own AI.

**Observed** on Vulkan. The data phase points the Wanderer start at the crossing before initial zone loading. The centre patch
used four [source tiles](../../docs/planet.md) and stayed resident during a round trip. Panning east queued the next patch,
then panning away released it. The camera and squad request neighbouring patches within 600 units and keep them within 2304.
One worker builds a patch at a time. Meitou applies terrain changes on its own command queue.

The local projection spans at most 3×3 native zones. It shares one simulation. Only terrain streams across the seam.
Towns, biome maps and population streaming still use native local coordinates. There is no global recentering.

## Record the globe reveal

With FFmpeg and libx264, run `bash mods/PlanetCircuit/reveal.sh "$HOME/Kenshi-Globe.mp4"` from the repository root.
The 24-second 1080p shot stays at The Hub. The camera pulls back, arcs around the planet and returns.
The player uses the same scale as nearby NPCs throughout. This mode skips the walking route.

## Record the scripted circuit

With FFmpeg and libx264 available, choose a new output file.

```sh
bash mods/PlanetCircuit/record.sh "$HOME/PlanetCircuit.mp4"
```

The recorder uses a temporary profile. It pipes 1280×720 RGBA frames directly into FFmpeg at 30 fps. Set `MEITOU_CIRCUIT_STEPS` to change the duration (default 27000 plus the final frame).

**Observed** in a Vulkan capture. The mod reads the Wanderer from a new game and stages nearby Hub exteriors.
A fixed-distance camera follows the traveller in a separate surface simulation. Playback is faster over water.
Character origins follow the streamed terrain height. Rig lowering scales with the world. The traveller swims at sea level.
Ocean colour is derived from depth. The log reports each crossing and the surface coordinates every 30 frames.

The route follows a great circle without collision avoidance. NPCs are placed on terrain without modelling elevated floors. NPCs and settlements stay in the normal planar simulation. The replay does not write travel back to a save.
