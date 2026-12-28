# Planetary surface simulation

See the [Zeppelin demo and full gameplay roadmap](planet-gameplay.md) for priorities and acceptance checks.

## Local planetary client

**Observed** in [PlanetSurface](../src/Meitou.Data/World/PlanetSurface.cs) and
[WorldLayout](../src/Meitou.Data/World/WorldLayout.cs). At ten world units per metre the original
29.4912 km map width spans a quarter great circle. Sea-level circumference is 117.9648 km,
giving 4429.5 km² over six equal faces (738.25 km² each), including ocean.

**Observed** in [planet.sh](../planet.sh). Follow the [developer quick start](../README.md#meitou-planet-experimental-developer-build).
Each launch builds the Release client incrementally. The profile is `MEITOU_PLANET_PROFILE`, defaulting to
`Meitou-Planet` under the XDG data directory. The script checks SHA-256 before extracting each downloaded pack
and reuses it under `assets/<release tag>/` in the profile. Allow 3 GiB for terrain extraction plus build and game caches.

Map priority is `MEITOU_PLANET_MARS` (folder or TIFF), then the profile’s [terrain folder](../tools/MarsTerrain/README.md#planet-folder),
then a single root `Mars-*.tif`, then the published terrain. Only custom maps need Node.js to regenerate the climate grids.
`--zeppelin` uses the prebuilt mod pack in an isolated install. Supply `KENSHI_PATH` or a root `meitou.local.json`
with `kenshiPath` (the latter needs Python 3). Set `MEITOU_PLANET_BUILD_MODS=1` to rebuild mods from local art and code.

Fresh Wanderer and `--outpost` starts set base stats to 100 and the squad balance to 1,000,000 cats
before other launch commands. `--load` keeps saved stats and money.

**Observed** with the installed game on Vulkan. This local playtest starts Wanderer with an initially empty mod list.
The client runs population, player orders, AI packages, production, bodies, animation, surface movement,
construction, combat and [player carry and rescue orders](#jobs-combat-and-saves).
Original settlements belong to +Y. Mars has no seeded towns or residents.
The camera uses one coordinate frame with a [bounded view across neighbouring charts](render-terrain.md#planetary-gameplay-window).
It carries the [sky and ocean](render-water.md#planetary-crossings) through the same turn.

**Observed** in [planet.sh](../planet.sh) and [MarsOutpost](../src/Meitou.Game/Host/MarsOutpost.cs).
`./planet.sh --outpost` starts a fresh Wanderer on the coordinated +X terrace at (−34848, −43200).
The sixteen sites form one player town. A makeshift gate joins two wall sections east of the fields.
The shack, mine, automatic drill, two turbines and well support greenfruit and wheat farms, a water tank,
greenfruit storage, an automatic grain silo, a bread oven and a basket. The lead gets ordinary removable
farm and hauling jobs. Water goes directly from the well to the fields and oven. The tank is available
for separate storage orders. No research or ingredients are granted. Use `./planet.sh --load NAME` or pass a folder.
Loads preserve the saved layout and jobs. A plain launch leaves the terrace undeveloped.

**Verified** by `PlanetClientTests.Town_activation_only_tracks_home_viewers` and a saved outpost playtest.
The initial focus uses the player’s chart before the first snapshot. Preparing the view and pausing for
loading on Mars leave Kenshi towns at the same coordinates inactive.

**Verified** by `ConstructionTests.Mars_outpost_round_trips_as_one_player_town` and
`PlanetBuildingTests.Mars_outpost_gate_opens_between_two_solid_wall_sections`. Both wall links
meet the gate. Sweeps through the opening follow the live door state and the two wall spans block movement.
`ProductionTests.Mars_outpost_jobs_deliver_bread_after_a_full_harvest` checks a skilled farmer starting
empty, harvesting a full wheat crop, replanting and delivering bread. Supply the coordinated terrain
and climate directories as `MEITOU_PLANET_MARS` and `MEITOU_PLANET_CLIMATE` to include terrain,
tree collision and building navigation. Without them the test uses flat terrain and synthetic climate.

**Verified** by `ProductionTests.Mars_outpost_feeds_its_resident_while_a_squadmate_is_away`.
The ordinary hungry player goal walks to an owned store in the current outpost and takes one item.
Matching coordinates on another face cannot supply it. **Observed** with the saved bakery after harvest.
The farmer ate repeatedly over three game days while continuing field work. Backpack sharing uses
surface distance and height. Only the home chart includes level containers and NPC food looting.

**Observed** in [WorldMap](../src/Meitou.Game/Ui/WorldMap.cs) and [GlobeAtlas](../src/Meitou.Game/Ui/GlobeAtlas.cs).
In planetary mode M opens a globe. Left-drag to rotate, right-drag horizontally to roll around the centre,
scroll to zoom about the pointer and right-click to order movement.
[Centering](../src/Meitou.Game/Ui/GlobeMap.cs) puts Kenshi’s north (−Z) up. At the centre of +Y,
+X points right as on the installed GUI_Map.dds. Pixels, markers and clicks share this orientation.
The exported heights define the other coastlines and shade the
[Tharsis and Elysium paintings](../assets/globe). X/Z-only pins and pings belong to +Y.
**Verified** on Vulkan by rotating from home and zooming with the buttons in both UIs, placing a move flag
on Elysium in Faithful and on Tharsis in Meitou.

**Verified** by exporting the coordinated charts with [PlanetMap](../tools/Meitou.Tools/PlanetMap.cs).
Run `dotnet run -c Release --project tools/Meitou.Tools -- planet-map <terrain-folder> world.png` for a 4096×2048
equirectangular PNG. Optional trailing arguments set even width and centre longitude (127° by default, measured east from +Y).

**Observed** in [PlanetChartFiles](../src/Meitou.Game/Rendering/Terrain/PlanetChartFiles.cs) and [planet.sh](../planet.sh).
Generated faces use their exported heights through the seams, without the single-map taper. +Y keeps the home taper.
[Climate generation](../tools/MarsTerrain/climate.cjs) runs across Tharsis (+X, −Y, −X) together before splitting the grids by face.
Kenshi stays on equatorial +Y. On southern Elysium (−Z) the generator assigns 65% of land to Ashlands, 20% to exposed rock,
10% to steppe and 5% to sheltered grassland. It scales grass and runoff moisture to 35% on steppe
and 4% on rock and ash. This affects cover, not temperature.

**Observed** in [MarsLandscape](../src/Meitou.Data/World/MarsLandscape.cs).
`MEITOU_PLANET_CLIMATE` points to the class grid with moisture in its `.wet` companion.
For a folder it names the directory of per-face grids. The renderer streams a seven-by-seven zone window on each generated chart.
Foliage uses the same [climate and runoff rules](../src/Meitou.Data/World/MarsClimate.cs) and
terrain heights. The same grids feed [resources and weather](#biomes-weather-and-resources).

**Observed** in [PlanetCanopy](../src/Meitou.Simulation/Planet/PlanetCanopy.cs). The simulation
reads the same placements as the renderer. Mars foot movement checks the scaled navigation cutters.
Flight checks transformed bounds of the trunk and leaves, including neighbouring zones. The camera follows
the lead across edges and projects held crew just beyond the edge while their stations straddle it.
See the [tested scout route](planet-gameplay.md#fly-the-route).

**Verified** by [MarsLandscapeTests](../tests/Meitou.Tests/World/MarsLandscapeTests.cs).
A flat woodland fixture with base-game layers produces repeatable placements at the alternate terrain
height. Submerging the same zone removes all mesh instances. Returning to +Y selects the home maps.

**Verified** by [PlanetClientTests](../tests/Meitou.Tests/Simulation/PlanetClientTests.cs).
A move beyond the eastern edge of +Y continues on +X and changes the camera chart without changing zoom.
Kenshi town activation ignores player boxes and camera focus on other faces. The renderer applies
the same coast taper to the fine and coarse height windows.

**Observed** through the [control channel](agent-playtest.md). To exercise a short crossing from the Hub,
select the Wanderer, use `tp 147446 0` to reach the coast and `order move 147482 0` to cross it.
For the single MOLA crop use `tp -79884 57024`. On the coordinated atlas that spot is ocean.
For a woodland survey on the atlas use `tp -35280 -40176`, `camera focus c:0.0`, `prospect` and `step 60`.
For the return use `tp -147446 0` and `order move -147482 0`. The two coast crossings are swimming.

**Observed** with the 88° MOLA crop centred near 266.50° E, 16.41° S, sea +2,856 m, gain 0.50.
On +X, use `tp -17656 -28500` and `camera set --pos -18324 -28682 --zoom 78 --pitch 17 --yaw 36`
for the western rim. To inspect the dry branch, use `tp -22464 -33750` then
`camera set --pos -22464 -35100 --zoom 1600 --pitch 28 --yaw 95`.

## Planet asset releases

**Observed** in [planet-release.py](../tools/planet-release.py). Run `tools/planet-release.py planet-assets-v2` with a new
numeric version to build under `artifacts/<tag>/`. Use Python 3.11+, the Release client, Bash, .NET 11 SDK, Node.js,
FFmpeg, unzip, the four-face terrain folder and the local art inputs for [Zeppelin](../mods/Zeppelin/build.sh)
and [wildlife](../Worm/build.sh). A source checkout alone lacks the art. The script regenerates climate in temporary
storage and checks each ZIP entry against its input. Both packs extract under one root containing `terrain/`,
`planet-climate/` and `mods/`. The client and Kenshi data are separate.

With GitHub CLI authenticated, add `--publish` to build and publish to `shi-yan/meitou-planet` at remote main.
Use `--reuse --publish` for an existing local build or to resume a matching draft. GitHub SHA-256 digests for both
ZIPs, `manifest.json` and `SHA256SUMS` must match before publication. Existing tags are never replaced.

## Biomes, weather and resources

**Observed** in [MarsResources](../src/Meitou.Data/Gameplay/Construction/MarsResources.cs) and
[MarsWeather](../src/Meitou.Data/World/MarsWeather.cs). Only +Y owns installed biome groups,
weather regions and hazard zones. The home schedule advances offscreen.
Generated charts use the land mask and moisture for groundwater, fertility, crop mix and water
consumption. Stone, iron, copper and carbon are underground fields for mining buildings.
The noise uses planet coordinates, so deposits stay fixed across saves. Prospect shows its
usual five layers with ore heatmaps on generated land. Cyan cells mark individual rocks
over those fields. Rendering and hand mining use the same foliage placement. A rock yields
at least 10% even in a poor field. Region names remain unset there.

**Observed** on Vulkan at +X. A skilled worker right-clicked the surveyed iron at (−34684, −42541)
and copper at (−32014, −36897) and extracted one unit of each at 56% and 10% yield respectively.
Both outputs and partial progress survived reload. Selecting a squadmate on +Z hid both machines.

**Observed** in WorldWeather and World.WeatherAt. Wind and rain fronts move with game hours.
The camera drives clouds, wet surfaces, water ripples and ordinary rain particles. Machines sample
their own positions even on a different chart from the camera. Oceans and charts without
climate data have no generated resources or rain.

**Verified** by [ProductionTests](../tests/Meitou.Tests/Simulation/ProductionTests.cs) and
[MarsLandscapeTests](../tests/Meitou.Tests/World/MarsLandscapeTests.cs). Well placement,
production and survey share groundwater. A passing shower supplies a Mars farm without
applying home dust. Iron yields repeat after rebuilding the field and match across +X/−Y.

**Observed** on Vulkan with the coordinated atlas. At +X (−35280, −40176), the Prospect window
showed 64% water, 82% fertility, 100% stone, 18% iron and 28% copper. At (−17656, −28500)
it showed 50% iron with a selectable heatmap. The same survey at sea returned five zeroes.

## Jobs, combat and saves

**Observed** with a Mars bakery and a Kenshi stone mine in the same local game. The squad bar,
member hotkeys and control channel use the full player roster. Selecting one worker changes the
displayed chart. In `observe --full`,
read each member's position on its own `face`. Use `select c:slot.generation` then `step 1` while
paused to inspect another settlement. Focusing a different portrait changes the camera lead
independently of selection. A swimmer ordered from +Y (147010, 64000) to +X (−136000, 64400)
finished within 10 units while the camera watched the mine on +Y. The move order's point check
and the [control channel](agent-playtest.md) use surface distance for planetary destinations.

**Observed** in a local game and on two clients of a dedicated server. From +X (−147402, 64366),
`order move 147000 64000 --face +Y` changed `anim-layers` from `swim idle` to `swim` and back at rest.
The [water state](game/pathfinding.md#water-states) and drawn depth use the actor's own chart.
For the selected swimmer, `observe --full` reported `skills.swimming` rising from 50.30 to 50.68
and `skills.swimSpeed` from 25.11 to 25.26 units/s. Athletics stayed at 58.9. A dry teleport restored standing.

**Verified** by [PlanetGameplayTests](../tests/Meitou.Tests/Simulation/PlanetGameplayTests.cs).
A carrier ordered one unit past the seam enters the requested face even within the arrival radius.
Both members stay together through reload.

**Observed** in [CarrySystem](../src/Meitou.Simulation/Carrying/CarrySystem.cs) and the local client.
Player loot, pickup, Kidnap, put-down and rescue orders run alongside NPC looting, arming and rescue.
Scavengers measure surface distance and height. Ground weapons stay local to their chart.
The [animal foraging job](../src/Meitou.Simulation/Carrying/CarrySystem.Forage.cs)
ranks bodies by surface distance. Both selection and collection require compatible, completed,
deployed storage on the worker’s current face. Carry offers rank by arc distance and height.
Within 128 chart units beyond the edge,
the interactive view includes downed bodies, crew and standing patients needing aid or a splint.
The simulation uses the original address.

**Observed** in [ProductionSystem](../src/Meitou.Simulation/Production/ProductionSystem.Errands.cs).
Corpse disposal and intruder removal use the worker’s chart for the body, building and destination.
Only +Y uses level gate regions. [Blood hunters](../src/Meitou.Simulation/Perception/SmellSystem.cs)
track the smell from corpses on their own chart. [Attack moves](game/ui-input.md#attack-move)
measure both arrival and hostile search range from the queued destination chart.

**Observed** with a standing patient at +Y (147380, 65430). A medic ordered from +X crossed the
edge and bandaged the injured leg. Bleeding stopped and the patient no longer needed aid.

**Observed** in [PlanetDoors](../src/Meitou.Simulation/Planet/PlanetDoors.cs). Eligible players and
NPCs open unlocked doors along their paths. A moving leaf holds walkers on their side until
[it opens far enough](game/locks.md#doors). **Verified** by control socket at the two-storey
Border Zone bar in zone 21.31. Right-click opened the door. Two guards reopened it to chase
the player outside, then followed the player back up the stairs to floor 1.

**Observed** in [WardenGoals](../src/Meitou.Simulation/Locks/WardenGoals.cs). Home-chart shopkeepers
use their [scheduled duties](game/locks.md#wardens-goals) to lock up and reopen doors. A closed, unlocked door
at the trader’s public shop also needs opening when the town loads during business hours.
**Verified** via the control socket in Stack. All seven shops and three bars opened after a midday arrival.
On a late arrival the seven shops locked up after 23:00 while the three bars stayed open.
**Verified** via the control socket at Slave Markets. All three used clothing shops were locked at
05:33 and open by 06:06.

**Verified** via the control socket in the Hub bar on +Y. [Loose item pickups](../src/Meitou.Simulation/Items/PickUps.cs)
use the indoor route to the floor near the item. A Wanderer took a wooden bowl, water jug and cup with Alt pickup
orders. All three appeared in inventory and the bartender witnessed the theft.

**Observed** in [LockSystem](../src/Meitou.Simulation/Locks/LockSystem.Doors.cs). Picking, cutting and breaking
container locks use the container’s interaction point and require its room and floor. **Verified** via the control
socket in the Hub. A high-skill Wanderer picked three locked containers in two buildings on +Y. In a separate run,
strength broke a lock of hardness 15 and a hacksaw cut through one of hardness 90.

**Observed**. [Shackle work](../src/Meitou.Simulation/Locks/LockSystem.Shackles.cs) requires a worker on the wearer’s chart.
[Residents](../src/Meitou.Simulation/Ai/AiSystem.cs) follow indoor routes to seats and training equipment.
A completed walk below a dummy does not satisfy its use range.
**Verified** through the control socket. At Rebirth one player slave picked another’s shackles
and removed them to the inventory grid. In the Hub watchtower a guard ran the knockout
training clip at height 1906, above the chairs at 1778.

**Observed** in populated Blister Hill on +Y. Closing and locking a door blocked navigation and
opening it after unlocking restored passage. Civilians noticed a sneaking player. A witnessed
kidnapping registered a 5,000 bounty.

**Observed** with a staged unconscious NPC near +Y (147380, 65430). Starting on +X, a swimmer
crossed to +Y to loot a first-aid kit. Repeating the approach with Kidnap attached the same NPC.
The swimmer returned to +X with the passenger and put them down there.

**Observed** with a player-built +X camp bed. The permanent rescue job ignored an unconscious
squadmate at matching X/Z on +Y, picked up a local patient and laid them in the bed. Reloading
restored the patient asleep and the other member on +Y. The setup used debug knockouts, a sleeping
bag and raised builder stats.

**Observed** after saving with a miner at work and reloading. With the farmer selected, the mine
advanced from 10% to 68%. With the miner selected, both crops grew and the Mars drill went from
three ore to five. A third member crossed from +Y to +X on a move order while both residents stayed
at their sites. Reloading on Vulkan restored all three portraits, both plots, five ore and one
stone with 35% progress on the next. Setup used debug supplies, research and stats for the mine
and staged the traveller near the boundary.

**Observed** with the −Y miner selected for 135,000 ticks. A stone mine at (13550, 0) produced
three stone. The ordinary +X farmer harvested and replanted both plots, milled wheat and baked.
Hunger rose from 2.41 to 2.70 without supplied food. Only the mine used debug materials and stats.
On a later harvest the farmer carried one loaf at the oven. After 130 ticks with the miner selected,
the farmer was empty-handed by the basket and the mine held five stone.

**Observed** over 135,000 ticks with a third member moved to the Hub by console after swimming
to +Y. Both +X plots went through harvest and regrowth, the mill and oven ran and the +Y mine
held ten stone. After reload both plots continued growing, the stone remained and the Hub
bartender opened a shop with 31 stock entries.

**Observed** after reloading a +X hauler carrying bread at the oven. The preferred
basket approach was blocked. The hauler reached another point in range and unloaded within 506 ticks.
[PlanetDetour](../src/Meitou.Simulation/Planet/PlanetDetour.cs) accepts a haul stop only when
the machine’s normal arrival check passes.

**Verified** by [PlanetGameplayTests](../tests/Meitou.Tests/Simulation/PlanetGameplayTests.cs).
A permanent follow job takes a squad member across the +Y/+X seam. Crossbows and carried turrets can
hit a target across it while ignoring a nearer chart coordinate on −Y. Bolts keep their launch frame.
On ocean charts a player walks into reach and lifts a squad mate across the seam. The pair crosses
together, reloads with the carry link intact and puts the passenger down three units away across the edge.

### Travelling squads

**Observed** in [population streaming](../src/Meitou.Simulation/Population/PlanetPopulation.cs).
Home squads use the [original grid and offscreen jobs](game/factions-squads-towns.md#off-screen-world).
Travellers unload as a squad and retain individual surface addresses, including bodies. They wait
in place outside the home map. A player within one zone width of any member can reactivate the
squad when that member's terrain is ready. Separated squads rejoin by surface distance.

**Observed** in a populated headless session. A knocked-out guard on +X unloaded while a player
remained at matching X/Z on +Y. Returning brought back one guard who entered combat.
After a forced death, saving with a nearby squadmate restored one lootable body. A player at
matching X/Z on +Y alone did not keep it. A two-person town squad with one resident carried
to +X and put down reloaded with one resident on each face, even with only the +Y resident nearby.

### Bodies and persistence

**Observed** in the simulation.
Unstuck checks towns and building ownership on the actor's chart and moves a passenger with its carrier.
A chart change before physics discards the old pose or proxy. During physics a free root crossing
an edge moves the rig into the new frame, rotating body offsets, orientations and velocities together.
Collision tiles are local to each chart. Bodies contact only bodies and statics on their chart.
Original level geometry belongs to +Y. [Moving obstacles](modding.md#carriers) use the carrier's
declared face. Terrain samples extend across tile edges.

**Verified** by [PlanetRagdollTests](../tests/Meitou.Tests/Simulation/PlanetRagdollTests.cs) with installed rigs,
both articulated and server root proxies. A +Z throw on +X continues along −X on +Z while a second
actor at the same local point on −X stays behind. A downed passenger released across the +X/+Y seam
falls on +Y. Two bodies at matching X/Z on Kenshi and Mars settle at their own terrain heights.

**Observed** on Vulkan. A knocked-out Wanderer settled on the Mars slope near X −79884, Z 57024.
After recovery the Wanderer picked up an unconscious squad member on +X and released them across
the western edge. Following the carrier onto +Y showed the passenger floating near X 147453.

**Observed** in the Vulkan client. Loading a two-member squad on +X restored both at the canyon.
After returning to the Hub, residents ran GoTo and Rest tasks. A move order took the player back to +X.

**Verified** by the disk round trip in PlanetGameplayTests. Character records carry the face, double
coordinates and active walk. Queued moves retain their destination face. A nearby standalone NPC
on +X activates from its saved members even without a squad template. `meitou-planet.dat` stores
the six terrain-presence flags and per-face edits. Keep the land/ocean layout when replacing terrain.

**Observed** in `ProjectileFlight` and `SaveCapture`. A new world starts with no in-flight bolts.
Loading drops unresolved shots. Damage already applied remains part of the target's state.

**Verified** by [ConstructionTests](../tests/Meitou.Tests/Simulation/ConstructionTests.cs) and PlanetGameplayTests.
At the same X/Z, player sites on separate charts found separate outposts. Building plans, snapshots
and save records carry the chart. A mounted turret accepts a worker on its own chart. A new save
samples ground height at each actor and building. Changed ground on reload moves walkers to the
new surface or sea level and shifts structures by the difference at each foundation.

**Observed** in the local client with a replacement +X heightmap. Furniture and mounts follow
the root foundation on their chart. A shack rose from 310.6 to 460 on a steep slope. Two stools
on opposite sides retained their 4.9-unit offsets from its origin. A flooded oven followed the
ground to 39.9 and its nearby worker surfaced at 100. All 18 site positions matched after a second
save and reload. The worker at the +Y mine kept operating.

**Observed** in the Vulkan client. A player placed a torch post on +X, reloaded the unfinished
site, crossed to +Y and back, delivered a building material and completed the post.

**Verified** by [ProductionTests](../tests/Meitou.Tests/Simulation/ProductionTests.cs) on identical flat
+Y and +X terrain. Manual transfers reject a machine on another chart at the same coordinates.
A +X storage hauler skips a nearer +Y producer. A well operator unloads to a +X tank and a farmer
fetches from it despite closer +Y tanks. Machines without a town handle join the nearest outpost
on their own chart. A +X generator powers the local lamp and leaves the overlapping +Y lamp unpowered.

**Observed** in the local planet client. Loose items keep their chart through a save using
`meitou planet face` on the item record (+Y when absent). Builders, haulers and pickup orders
use local drops. Level slots, camp claims and original zone cleanup only consider +Y items.

**Observed** after reloading two workers at the same X/Z on +X and +Y. Each saw only its own
building materials. The +Y view refused a +X pickup by ID. From 36 units away the +X worker
walked into reach and picked up one unit. The worker supplied a new stone mine with that unit,
then fetched the missing materials from a second +X stack. The +Y stack remained on the ground.
The setup used inventory overflow for the drops and raised skills after delivery to finish building.

## Coordinate audit

**Observed** with [planet-audit.py](../tools/planet-audit.py). Run
`python3 tools/planet-audit.py > /tmp/planet-refs.txt`. An isolated build marks local position
accessors, flat grid queries, zone lookup and selected walkability calls with compiler diagnostics.
Search for `Position.set`, `Position.init` and `SpatialGrid.Query` first. Confirm the caller's chart
before changing local calculations. This covers compiled references to the marked symbols only.

## Single-world simulation

**Verified** by [PlanetWorldTests](../tests/Meitou.Tests/Simulation/PlanetWorldTests.cs). Pass a `PlanetTerrain`
to the five-argument `World` constructor for one character table, one clock and one grid across all faces.
`CharacterHot.Surface` owns the double-precision position. `Position` reads or changes the local coordinates
as floats on the current chart. Rebuild code mods accessing the old field.

`MoveOrder.TargetFace` selects a destination. Great-circle travel keeps the character, cold state
and lasting ID through a seam and waits outside unloaded zones. `World.Grid.QuerySurface` uses sea-level
arc distance. The flat grid query requires a planar world. Set `MEITOU_MARS` to a Mars TIFF to run the
installed-terrain case with Kenshi on +Y, Mars on +X and four oceans.

**Verified** by `PlanetWorldTests`. Planetary replication packs the face, row and column as
`(face * 64 + row) * 64 + column`. Every one of the 24,576 zones has reciprocal neighbours,
including eight tiles counting the centre at a cube corner and nine elsewhere. Six characters at
the same X/Z decode in six distinct streams with their original faces. Two faction replicas receiving
their own zone subscriptions see each other when brought onto the same chart and lose sight on separation.

**Observed** on one Linux machine with a dedicated co-op server and two TCP clients. Give all three
the same `MEITOU_PLANET_MARS` and `MEITOU_PLANET_CLIMATE` content, separate `MEITOU_DATA_DIR` profiles
and `--no-gpu --low-end --texture-quality 4`. Use `--server --transport tcp --listen-bind 127.0.0.1 --listen 38803`
with a planetary save and `--connect tcp://127.0.0.1:38803` with distinct player IDs and control ports.
Changing the +X heightmap alone failed the join check with a `planet` difference.

**Observed** through `camera` and `observe --full`. The +X bakery showed 16 owned buildings and the +Y
mine one. Both seats retained the shared roster. Following a swimmer from +X to +Y and back left the
second camera on the working mine. After server save, reload and guest reconnect, both clients saw
the new unfinished stool at (−34838, −43344) on +X. The +Y view still showed only the mine.

**Observed** on a GTX 1080 Ti with the same server and two Vulkan clients using
`--headless --size 1280x720 --fps-limit 20 --low-end --texture-quality 4 --radius 0.6`.
Paired screenshots showed the +X settlement and +Y mine simultaneously. Both clients rendered the
same new shack scaffold on +X before and after server reload and guest reconnect. Following a swimmer
across the seam both ways left the other camera at the mine. Just inside +Y, `camera` still reported
+X as `drawnFace` over open water. The next sample five seconds later showed +Y.

**Verified** by [PlanetCombatTests](../tests/Meitou.Tests/Simulation/PlanetCombatTests.cs).
Idle NPCs search by arc distance for an enemy with a clear direct approach. Pursuit, melee hit boxes,
retaliation and animation root motion cross face edges. Actors at the same local coordinates on remote
faces stay outside the search and hit boxes. Combat uses ordinary attack orders and body damage.

**Verified** by [PlanetNavigationTests](../tests/Meitou.Tests/Simulation/PlanetNavigationTests.cs).
Active actors pin their occupied height tiles. A move waits for missing zones along the arc. The walker
sweeps its scaled footprint against spherical wall segments, including walls across seams. A bounded
local A* search detours around obstructions. Each tick checks the next leg against current geometry.
On +Y, blocked NPC walks and gate approaches can use a loaded polygon corridor to guide the local
search around a ridge. The corridor probe stops at 2,048 expansions. A step checks the polygons
underfoot before falling back to nearby edges on a slope. [Siege coverage](planet-gameplay.md#current-gameplay-scope).
Terrain edits affect slope checks only on their own face.

**Observed** in [PlanetDetour](../src/Meitou.Simulation/Planet/PlanetDetour.cs) and a no-GPU Wanderer run from the Hub toward +X.
Long surface moves look ahead 576 units. A blocked leg uses a local polygon corridor or a wider grid with finer steps
for narrow exits. Temporary stops favour outdoor ground away from the last 32 leg origins. The home mesh loader prioritises
the next zone on the route. Unloaded ground delays the stride at the boundary. The original destination stays on the order.
**Observed** via the control channel. A single move from +Y (146000, 0) to +X (−139500, 0) crossed the seam
and ended within 11 units of the target.

**Observed** in [PlanetSpace](../src/Meitou.Simulation/Planet/PlanetSpace.cs) and MovementSystem.
An AI walk to the same failed goal on the same face waits five seconds before retrying.
Blocked pursuits retry after half a second while checking each direct stride. Missing geometry incurs no delay.
Explicit player moves bypass both delays.

**Verified** by [PlanetBuildingTests](../tests/Meitou.Tests/Simulation/PlanetBuildingTests.cs) with the installed
Kenshi levels. A `WorldSession` constructed with `PlanetWorldSource` streams the Hub on +Y. A walker
keeps its elevated building floor. A wall blocks a sweep on +Y and leaves the same X/Z on +X clear.
Releasing the home zone unloads its mesh while the ocean actor remains.

**Verified** by PlanetBuildingTests and PlanetRagdollTests with `MEITOU_MARS`. A player Storm House
on +X blocks a wall crossing and supports walking on its upper floor. The host door table blocks
and reopens the entrance. Articulated bodies and server proxies land on the upper floor.
Parallel throws pass through the closed door leaf and stop at the adjacent wall in both physics
paths. Dismantling removes the mesh and collision triangles on the next tick.

**Verified** by `PlanetBuildingTests.Gate_and_walls_block_on_both_sides_of_a_turning_edge`.
A gate spanning +X and +Z uses one door key. Both charts include the projected geometry before
the walker crosses. The sweep checks both sides of a diagonal step and ignores the artificial
tile perimeter for body clearance. Solid wall spans on each side remain impassable.

**Observed** in the coordinated client. An installed makeshift gate straddled +X and −Y.
Closing and locking it stopped the walker. Unlocked, it opened on approach. Both walls and the gate
survived reload. Their two owning charts retain separate outpost records. Use the owning building’s
door panel for open, close and lock commands. Door picking is local to its chart.

**Observed** in the simulation. With navigation attached, each non-home chart streams meshes near
actors for zones reached by player placements. The builder uses that chart's terrain and edits,
without home seeds, foliage, map features or disk meshes. Placement changes invalidate affected
zones. Physics reads the same placements independently of mesh build completion and camera selection.

**Observed** in the engine. Give `PlanetWorldSource` a `PlanetTerrain` with Kenshi on +Y and a dedicated
`NavSystem` for that install. Dispose the session before the service and maps. Only one world may tick
against a source at a time. The home mesh covers the original map outside the 2,304-unit coastal taper.
The interactive client uses its population streamer for home navigation. In standalone simulations
active home actors request tiles within 768 map units on each axis, subject to `LoadedZones`.
Each tick takes one mesh snapshot. Pending geometry holds movement. In standalone mode a change
of home terrain patches invalidates the requested meshes. Native polygon routes are checked against the same sweep as movement.

Supply additional static walls through `World.Planet.Navigation.SetWalls` between ticks.
Terrain uses sampled navigation triangles at most 4.5 units apart. Walls use continuous arc tests.
The fallback search expands at most 1,024 queue entries on a 9-unit tangent grid. It can miss narrow passages
or long detours. Unqualified spatial objects and events belong to +Y. Planetary
subscriptions follow squad members. The [separate processes](#native-face-worlds) exercise a different mode.

**Observed** in [PlanetSpace](../src/Meitou.Simulation/Planet/PlanetSpace.cs). When a player
selects a different starting town on +Y before its mesh arrives, terrain height can leave a
squad member under a floor. Before the first stride on the loaded mesh, an unmoved member
whose height fails the standing check gets the walkable layer selected using the town height.
The correction preserves orders.

### Dedicated server load

**Observed** on Linux, i7-7700K, 32 GB RAM, Release, populated planetary save, three simulation
threads, clans, on-demand navigation and local TCP. The server and bots shared the machine.
A local [bot client](../src/Meitou.Simulation/Replication/Bots/BotClient.cs) variant confirmed
character creation, selected configured town indices and tracked displacement. The stock bots
left new clans [suspended](../src/Meitou.Simulation/OfflineProtection.cs) at creation.
Each clan had one character and issued random short moves every six seconds on average.
All moved at least ten units. Some destinations had no path.

**Observed** on +Y with the same save, 13 cyclic spawn choices and 1,277 town characters per
105-second run. A local simulation trace measured the final minute. The 100-client baseline ran
player detours synchronously with the same bot seeds. The recovery column measures time spent at
15 Hz during loading before [Slowshift](simulation.md#server-scaling) returned to 30 Hz.

| Clients | Player search | Ticks/s | Mean ms/tick | p99 ms/tick | Ticks over 33.3 ms | Recovery |
| ---: | --- | ---: | ---: | ---: | ---: | ---: |
| 100 | Synchronous | 28.7 | 19.3 | 81.3 | 251 | 21.5 s |
| 100 | Sliced | 30.0 | 16.6 | 32.4 | 14 | 13.0 s |
| 64 | Sliced | 30.0 | 14.7 | 30.5 | 15 | 10.6 s |
| 32 | Sliced | 30.0 | 13.4 | 21.3 | 7 | No shift |

**Observed** across the 100-client runs. Of 1,535 sliced orders with displacement, 1,455 moved
on the first simulation tick. From first movement processing to first displacement, p99 rose
from 13 to 332 ms including loading, with an 811 ms maximum. In the final minute p99 rose from
13 to 200 ms. At 32 clients p99 was 865 ms including loading and 139 ms in the final minute.
These timings exclude network and input queuing. Walk failures remained frequent.
Single-character clans do not exercise group routing.

**Observed** with five-member Nobodies clans, 13 cyclic spawn choices and 1,166 town characters.
In 125 seconds of group moves from 100 clients, all 500 members displaced over ten units.
The final minute averaged 30.02 ticks/s with p99 start delay 6.60 s among moves that started.
Of 10,270 individual walks, 863 failed and 1,078 finished. The other 8,329 had no terminal
result before replacement or the end of the run. A lower failure count alone cannot establish arrival.
In a separate 260-second run with 50 such clans attacking nearby NPCs in five waves, all 250
entered combat. The final minute averaged 30 ticks/s with p99 tick time 31.2 ms.

**Observed** on the same setup in two local TCP runs. Each of 100 five-member squads received
the same three seeded clicks on both builds, 80–500 units from its starting position. Each new
click waited for all five members to finish or fail. All 1,500 walks per build resolved.
Arrival includes the [move order ending near its point](../src/Meitou.Simulation/Player/OrderQueue.cs).
Distances below use the original click, before any goal adjustment. Times cover completed walks
from first processing, including route waits.

| Build | Arrivals | Within 12 units | All five within 12 | Failed | Median / p95 |
|---|---:|---:|---:|---:|---:|
| `12ec7c5c3` | 895 | 895 | 159/300 | 605 | 5.32 / 27.48 s |
| `46ff5fa75` | 976 | 937 | 166/300 | 524 | 5.51 / 38.13 s |

**Observed** in three 260-second runs with 100 clients on the same setup. Five waves of 20 began
attacking nearby NPCs at 45-second intervals starting at second 25. Over seconds 60–255, synchronous
combat and treatment searches gave 28.8 ticks/s, p99 86.7 ms and 35 ticks over 100 ms. Sliced searches
gave 29.9 and 27.3 ticks/s, p99 41.4 and 57.1 ms and one and four ticks over 100 ms respectively.
The second run with slices also traced first aid and ended at 15 Hz. Combat outcomes varied.

**Observed** in a 100-client repeat with both scheduling choices logged for the same waiting searches.
Across 678 oversubscribed batches containing medics, submission order would have assigned 1,233
slots to additional medics for a patient already represented in the batch. Patient-aware scheduling
assigned 995. Total search work varied between runs. The p95 wait for a medic's route
decision was 3.30 s across 216 completed waits.

**Observed** in a separate 80-second diagnostic with 32 clients and synchronous searches.
Of 604 failed uncached NPC GoTo searches, 425 final destinations passed a stationary footprint
check near the walker's floor. Of those, 233 exhausted the 1,024-entry limit, 190 ran out of
reachable grid nodes and two failed before grid search. A long walk can fail at an intermediate
target. A blocked final footprint alone does not identify the cause.

### Movement cost

**Observed** in [NavmeshWalkability](../src/Meitou.Simulation/Navigation/NavmeshWalkability.Slide.cs).
Planetary walkers share the ordered blocked edges of nearby polygon cells by zone stamp and door
version. Each checks its own floor, direction and radius. The cache holds no meshes or saved state.

**Observed** in [PlanetSpace](../src/Meitou.Simulation/Planet/PlanetSpace.cs). Inland +Y player
conversations, door orders and indoor pursuit use native floor paths when available. Melee
requires the swept floor to reach the opponent’s height. Solo moves between inland +Y points
can follow provisional roads beyond loaded tiles. Cross-chart moves use surface routing.
**Verified** by control socket on +Y. A single globe order from (-50221, -793) to (-18746, 2105)
finished within 11 units of the destination.

**Observed** in [OrderSave](../src/Meitou.Simulation/Saving/OrderSave.cs). Chart-qualified moves
resume in queue order when no active surface goal was saved.

**Observed** in [KenshiNavigation](../src/Meitou.Simulation/Planet/KenshiNavigation.cs).
A player move order off the loaded home mesh uses the native goal polygon search and aims one
footprint inside its edge when the floor and line of sight permit. For distant goals the planner
uses the loaded floor even when it lies above a single step from the start. Every stride still
checks its own reach, clearance and walls. Workers reuse exact floor queries within one streaming
tick and exact line-of-sight endpoint polygons within one immutable navigation world. Door checks
still run on each segment.

**Observed** in [PlanetSquadRoute](../src/Meitou.Simulation/Planet/PlanetSquadRoute.cs).
A multi-character inland move can share the first detour for trips of at least 200 units, with
starts within 200 and destinations within 80. Each member checks the remaining legs against live
geometry and retains its own destination. A failed join falls back to an individual search.
Members try the shared path at most once per order. In a no-GPU playcheck near the Hub, two
selected characters starting ten units apart shared three waypoints and finished within 13 chart
units of their click. Other clicks still failed when neither character found a route.

**Observed** in [PlanetRoutes](../src/Meitou.Simulation/Planet/PlanetRoutes.cs). Inland walkers
can reuse a detour for identical endpoints, floors and footprint. This includes waiting for a
missing tile. Publishing a mesh, changing a door or replacing walls invalidates the results.
External zone gates and machine-specific haul checks bypass the route cache. A short blocked inland
GoTo stride can reuse an identical rejection until collision inputs change. Pending strides are retried.
Independent inland NPC follower searches share the simulation workers. They finish before
the action phase and apply in slot order. Terrain streaming and actor writes stay on the tick thread.
A follower that cannot take a new route's first stride retries on the same schedule as a
failed search, even when the leader moves. An NPC on a slower cadence can wait two seconds while more than
1,500 units behind its leader. Nearby actors, combatants and carriers keep the usual half second.

**Observed** in [PlanetSpace](../src/Meitou.Simulation/Planet/PlanetSpace.cs) and PlanetRoutes.
The local corridor probe has a 1,024-iteration limit. An inland NPC walk, gate approach or
retry of a blocked combat pursuit can also use a 2,048-iteration corridor to guide the next
leg around a distant corner. Each stride still checks collision. For inland NPC GoTo orders up to three new fallback
searches get eight queue pops each and three older ones get 24 each, in submission order.
Each keeps its own A* frontier and 1,024-pop limit. A walker waiting for a route still attempts its
direct stride. Only requests repeated this tick get work. Unrequested searches expire after 30 ticks.
Local searches survive unrelated mesh publication when the surrounding nine zone stamps match.

**Observed** in [AiSystem](../src/Meitou.Simulation/Ai/AiSystem.cs) and PlanetSpace.
Shopping, town patrol, sleep and relaxation share a five-second delay after a failed NPC walk.
Patrols redraw a destination. Shoppers skip the failed shop for 20 seconds. On the inland
Kenshi mesh, patrols prefer a clear first step among ten draws. Shoppers check up to four
equally eligible buildings, accepting counter shops without probing the building origin.
Both keep the first legal choice if every approach needs a detour. The check sweeps one
footprint radius and treats missing mesh data as inconclusive. When an inland shopping
search runs out of candidates before 512 pops, it retries at half spacing on the next
worker turn. Both passes share the 1,024-pop limit. Missing tiles suspend the search.
If the first stride clips a corner, these walkers can take a diagonal step within their movement budget
when both legs clear the footprint and the step gets closer to the waypoint.

**Observed** in [TownPlaceClaims](../src/Meitou.Simulation/Ai/TownPlaceClaims.cs) and PlanetSpace.
When an outside town guard reaches the three-attempt limit on a failed planetary walk,
it releases the post. For 20 seconds its random draws skip that building and post index
pair. Other guards can claim it, and a guard already standing on a free post keeps priority.

**Observed** in [CombatSystem](../src/Meitou.Simulation/Combat/CombatSystem.cs). Melee fighters
at striking distance use the attack clearance query to step sideways away from nearby allies.
Coincident fighters break ties by slot. The step uses footwork speed and sweeps the terrain.

**Observed** in PlanetRoutes and PlanetSpace. Inland attacks use the walk queue in every mode.
Dedicated servers also queue treatment and player GoTo orders. A blocked fighter keeps
a pending search aimed at one position of the same opponent while still trying live strides.
A change of chart or movement beyond the 12-unit pursuit tolerance invalidates the answer.
A blocked first stride on a new combat route uses the usual half-second retry interval.
NPCs have separate slots for three new combat or treatment searches at 16 pops each and three
continuations at 48 each. For each patient the nearest new medic and oldest continuing request
compete with fighters in submission order. Additional medics fill spare slots in submission order.
Each medic keeps its own route and the [patient selection rules](game/ai-tasks.md#medic-jobs) still apply.
Queued player searches try eight pops immediately,
then use three new slots at 48 pops each and three continuations at 72 each. Shared requests use
the highest priority still waiting that tick. All retain the same total search limit. Followers
and hauling bypass the queue. Tick profiles separate streaming, strides, detours and followers
under movement.

**Observed** in PlanetRoutes and [CrimeSystem](../src/Meitou.Simulation/Crime/CrimeSystem.cs).
Workers take individual searches in descending order of pop budget. Results still publish in
queue order. With at least 32 nearby candidates for a non-sneaking player, workers also check
witness visibility. Reactions run in slot order after all sight checks finish.
[PlanetTerrain](../src/Meitou.Data/World/PlanetTerrain.cs) publishes occupied tiles for rays.
Rays interpolate the same four raw samples from a resident tile or the source map, then apply
height scaling and coastal taper. Arc samples share the starting frame and skip destination yaw.

**Observed** with [planet-bench.py](../tools/planet-bench.py). Load the same save in a fresh Release
client for each run. Use `--no-gpu --low-end --texture-quality 4 --no-audio --control-port 38742`
and compare `--sim-threads 1` and `--sim-threads 4` separately. Once loaded, run
`python3 tools/planet-bench.py 38742 --actor c:1.0 --snapshots <new-folder>` with the resident
to focus. The tool pauses, steps six ticks (or to `--start-tick N`), waits ten seconds for streaming and times eight
300-tick batches. Each time includes the local step command round trip. Observations are outside
the timer. Compare total ticks divided by total seconds, batch times, initial tick, roster, animal
counts and movement. Tile arrival timing can differ between launches.

## Geometry tool

**Observed** in `meitou-tools planet` with the installed Kenshi heightmap. The command runs separately from the playable world.
Start on +Y at map X/Z, facing +Z at 0° or +X at 90°. A circuit takes four map widths (1,179,648 game units).

```sh
dotnet run -c Release --project tools/Meitou.Tools -- planet 0 0 0 73728 16
```

The command places one traveller per face and moves the +Y traveller. Each row gives its face, zone, map coordinates,
height, local yaw and the birth faces of other travellers within 25 units. `PlanetTerrain` shares the base heightmap,
accepts separate patch sets per face and tapers the outer half-zone to a common seabed. Steps sample land or water
at the destination. They do not check obstacles or choose a route.

**Verified** by `PlanetSurfaceTests` on synthetic data.

- `SurfacePosition` uses map height (sea = 100). `PlanetSurface` projects six equiangular charts onto a sphere in double precision.
  Local X follows increasing chart X, up is radial, Z completes the orthogonal frame.
- `PlanetZone` pairs a face with a source zone. Each cardinal edge step has a reverse step at the same physical boundary.
- `SurfaceMotion` transports heading along a great circle. `PlanetPopulation` copies positions and headings from a
  `WorldSnapshot` once per face. Identity combines birth face and source character ID and survives a crossing.
  Neighbours use sea-level arc distance regardless of elevation.

**Verified** by `PlanetTileTests` with the installed heightmap. Each face has 64×64 source tiles. A tile includes 257×257
height samples so adjoining tiles share their last grid line. Each `PlanetTerrain` caches up to nine unpinned tiles by face and zone,
evicts the least recently used one on a miss at capacity, and invalidates a face when its terrain patches change.
Reduced test maps use direct sampling. The face selector overload resolves one heightmap per face at construction.
A null source gives a bed at zero and travel at water level without loading tiles.

[PlanetCircuit](../mods/PlanetCircuit/README.md) provides a playable +Y/+X crossing and a separate scripted great-circle replay.

## Native face worlds

**Verified** by `PlanetFaceWorldTests`. The [face grid](../mods/PlanetCircuit/FaceGrid.cs) gives all 24,576 native
zones distinct layer keys. Two Meitou worlds at the same X/Z can reuse the same slot, generation and patch id
while their character grids and terrain edits stay independent. The face tag qualifies local character handles.

**Observed** with simultaneous Vulkan sessions on +Y and +X. At X −79883, Z 57024, each world had its own
Wanderer (slot 0, generation 0). Their ground heights were 740.3 and 335.4. Moving on +X left +Y unchanged.
A debug teleport on +X from zone 14.44 to 17.15 streamed a new set of climate layers and the character
walked to the requested point. These are separate Meitou processes with independent clocks and saves.

**Observed** on Vulkan for −Y. The ocean launch loaded no placed buildings, map features or towns.
`planet-location` reported NegativeY/32.32 and a movement order advanced the swimmer across the water.

### Shared party checkpoints

**Verified** by `PlanetTransferTests` and [coordinator tests](../mods/PlanetCircuit/coordinator/test_campaign.py).
The [campaign controller](../mods/PlanetCircuit/README.md#shared-campaign) keeps one owner. It checks the parked files,
closes the departing process and moves the party into a fresh copy of the destination save. Only a matching
in-game save commits the new owner. A failed arrival leaves the departure checkpoint available for recovery.

**Observed** in Vulkan sessions. A Wanderer travelled from Mars to Kenshi and back. Both saves retained
the same persistent ID and two equipped items. The return to Mars zone 14.44 carried a 444-cat increase
and the clock advanced from day 1 at 16:00 to 16:01.

### Simultaneous multiplayer

**Verified** by `test_multiplayer.py` in the [coordinator](../mods/PlanetCircuit/coordinator/). The controller
pins each player key to one face, checks clan bindings and prefixes saved character IDs with their face.
A lead of two or three game minutes reduces the leading server to 0.75×. Larger leads pause it until
the other catches up. The journal advances only after both native saves succeed. A failed second save
leaves the previous pair selected. A hash mismatch blocks a restart.

**Observed** with [two local servers](../mods/PlanetCircuit/README.md#local-multiplayer) and two Vulkan clients.
Simultaneous movement orders moved the Mars player from X −79884 to −79855 in zone 14.44 and the Kenshi
player from −50979 to −50949 in zone 20.32. Both saves assigned the same numeric lasting ID to different
players in local clan `clan_1`. Their authenticated keys differed.

## Legacy simultaneous regions

**Verified** by `PlanetChartFilesTests`. Each `PlanetRegion` reserves a fixed 3×3 block of native zones and projects
it onto one non-home face. `PlanetChartFiles` routes positions in both directions without a current observer.
The atlas rejects overlapping blocks, blocks without a buffer zone and intersecting spherical bounding circles.
A position on +Y retains its native X/Z outside reserved blocks. Reserved home addresses and unmounted
locations have no native inverse. Native AI and navigation still measure distances in the flat grid.

**Verified** by `PlanetStreamingTests`. A streamed zone uses its original anchor's tangent frame, including
at the shared edge. The inverse lookup uses the current ownership index. Players request the next ring
in stable order and keep zones within two steps on either axis. Protected zones cannot be allocated or evicted.

**Observed** in the Vulkan hybrid landing. The controller placed characters near the eastern boundaries
of both landings. They walked across into separately generated zones. With one character still present
the southern extensions stayed mounted. After both left, six tiles retired. Returning restored the
Mars biome and the same walking height at the destination. A debug teleport before the local terrain
finished loading briefly reported a lower height than the subsequent walk at that position.
