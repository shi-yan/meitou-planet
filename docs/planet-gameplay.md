# Planet gameplay roadmap

The first milestone is a **continuous low flight from Kenshi to a vegetated Mars** using the
[Zeppelin scout](../mods/Zeppelin/README.md) in the [single-world client](planet.md#local-planetary-client).
Keep one clock, craft, crew and world throughout. The base planet leaves Mars free of seeded settlements,
factions and NPCs. The separate face servers, projected landing zones and scripted globe replay are references.

## Current gameplay scope

**Observed** in the [planet client](planet.md#jobs-combat-and-saves). One world supports travel,
settlements, production, combat, rescue and saves across charts. [Two remote clients](planet.md#single-world-simulation)
can work on different continents. New terrain has no seeded towns or native population.

**Observed** in [GameSaves](../src/Meitou.Game/Host/GameSaves.cs) and
[StandardSystems](../src/Meitou.Simulation/StandardSystems.cs). Planetary sessions run dialogue, trade,
police, jail and NPC kidnapping. The [town duties](../src/Meitou.Simulation/Kidnap/TownGoals.cs)
on the globe cover player food retrieval and NPC cage delivery. [PlanetDoors](../src/Meitou.Simulation/Planet/PlanetDoors.cs)
handles door controls. [LockSystem](../src/Meitou.Simulation/Locks/LockSystem.cs) handles cage orders,
release and assaults using the home map's gate regions.

**Verified** by [PlanetRaidTests](../tests/Meitou.Tests/Simulation/PlanetRaidTests.cs) with base-game
campaigns requested directly on flat terrain. Anti-Slavers from Spring and United Cities hunters from
Heng march to a player wind generator on +Y, fight the Wanderer and win with open defences.
Advancing the clock past the withdrawal period releases the platoons. The Anti-Slavers delay
when the only defender is on +X. On a server, the hunters wait to announce until the remote
camera returns to +Y, even at identical coordinates. [SeatCameras](../src/Meitou.Simulation/Population/SeatCameras.cs)
keeps off-face views out of Kenshi town queries.

**Verified** in the same tests. With hostile relations and two defenders inside a walled +Y outpost,
the Anti-Slavers break the locked gate, enter the courtyard and fight. The test builds both navigation
zones from flat terrain and installed building geometry. The gate regions come from `NavSystem.LabelGates`
as in [NavStreamer](../src/Meitou.Game/Host/WorldSync/NavStreamer.cs). [PlanetAggro](../src/Meitou.Simulation/Planet/PlanetAggro.cs)
lets a raiding squad target a hostile player behind a locked route on +Y. Melee still requires a clear path.

**Verified** by `Natural_siege_resumes_after_reload` on the installed +Y heightmap. One outpost
has a leveled plot. The other is across a ridge on unmodified ground, with a west-facing gate
and walls pitched along the slope. Only the Sand Ninja town is populated. The test advances time
between territorial rolls at default odds and relations. After the announcement and first gate
damage, a disk reload restores the assault, locked gate and damage. The attackers breach it,
incapacitate a defender and win with open defences. The assault package can target defenders
while the factions are neutral.

**Observed** in the ridge scenario above with all 304 sites, town buildings, roads and biomes.
The headless Release simulation used two threads on an i7-7700K and a 3×3 navigation area around
the defenders. At campaign start, three additional player characters kept Heng, Heft and Stoat
active with their town-centre navigation zones loaded. Figures cover the march through first
gate damage, excluding setup and disk I/O. Characters are counted at first damage.

| Seed | Characters | Mean / p99 tick (ms) | Corridor searches | Failed / finished walks | After reload |
| --- | ---: | ---: | ---: | ---: | --- |
| 55 | 255 | 5.45 / 31.71 | 51,836 | 800 / 535 | Breach, victory |
| 5 | 257 | 2.96 / 7.42 | 54,808 | 1,064 / 626 | Breach, victory |
| 42 | 262 | 4.26 / 33.09 | 47,827 | 1,007 / 424 | Breach, assault timeout |

Walk counts cover all characters reaching `FailWalk` or `FinishWalk` in planetary movement.
No corridor search exceeded `NavQuery.MaxIterations`. Without the three distant characters,
seed 55 had 42 characters, 2,175 searches and 83 failed walks. Across the three loaded marches,
179 of 34,890 ticks exceeded 33.33 ms. In an extended seed 42 replay, one defender was down
and the campaign reported `FoughtPlayer` and `AssaultTimedOut` at tick 11,858 after reload.

**Observed** by tracing the active AI row at each planetary `FailWalk` in those three replays.
All 2,871 march failures were NPC walks. Shopping accounted for 2,149, town patrols 511,
guard posts 114, travel to a package target 55, relaxing 24 and returning to bed 18. Of the shopping
failures, 1,116 had a route but could not take the first step. The 2,149 attempts covered
545 distinct combinations of seed, character slot and destination rounded to 0.1 units.
Of all march failures, 1,804 started within 3,000 units of Heng, 617 near Stoat and 341 near Heft.
After reload, shopping and patrols accounted for 1,435 of 1,523 failures across all three runs.

**Observed** in seed 42 after the breach. [Combat pursuit](../src/Meitou.Simulation/Combat/CombatSystem.cs)
calls `PlanetSpace.Step` directly, outside the failed-walk count. At tick 3,122 the defender
and four attackers targeted opponents across the wall. None found a local pursuit route.
Probing the same positions with `PlanetDetour.Prepare` and corridor guidance returned a first
leg for the defender and three attackers. The 61 failed `TravelToTargetPackage` walks after
reload were one other NPC retrying the same first step over 7,000 units from the gate.

**Observed** in the same seed. Two other raiders had a clear attack path but stood 0.013 units apart.
[CombatSystem.NearestFriend](../src/Meitou.Simulation/Combat/CombatSystem.Act.cs) measured
less than the 6.5 units each needed to swing. In a controlled replay at tick 6,002, moving
one sideways on clear ground at the same horizontal distance from the defender let both
swing by tick 6,122. The campaign reported `WonWithOpenDefences` at tick 6,296.

**Verified** in the same tests. On a Black Dog visit, paying 4,000 cats starts protection without combat. Refusing the demand
leaves the balance unchanged and the leader walks back towards headquarters.

## Town gameplay

**Verified** with the no-GPU Wanderer start. A Talk order from the Hub spawn reached the bartender
inside the bar and opened the shop through a reply. Buying two building materials and selling one
preserved both balances and the remaining stock across quicksave and reload. Selling the last unit
restored both balances and the initial stock count.

**Verified** by [TradeTests](../tests/Meitou.Tests/Simulation/TradeTests.cs),
[PlanetGameplayTests](../tests/Meitou.Tests/Simulation/PlanetGameplayTests.cs) and
[ArrestTests](../tests/Meitou.Tests/Simulation/ArrestTests.cs). A chart change blocks a pending sale.
Talk range, knockout orders and cage admission exclude matching coordinates on a different face.

**Verified** in a no-GPU Squin session with teleportation for encounter setup. A witnessed assault
triggered an alarm and a 500-cat bounty. A guard carried the unconscious suspect upstairs into a cage.
The prisoner woke in the same cage after a reload and remained there after a move order.
After another reload and the ten-hour sentence, the game reported release, cleared the bounty
and allowed the character to walk across the upper floor.
[PlanetSpace](../src/Meitou.Simulation/Planet/PlanetSpace.cs) uses the home navigation mesh for
jail walks so a matching point below a cell cannot count as arrival.

| Milestone | Acceptance check |
|---|---|
| NPC approach and dialogue | In the Hub, approach a shopkeeper, talk, choose a reply and leave. A second player at the same coordinates on another face cannot join. |
| Trading | Buy and sell at the counter. Verify both inventories, balances and shop stock after save and reload. |
| Crime and stealth | Compare a hidden and a witnessed theft. Check stealth knockout, alarm, hostility and bounty. Exclude witnesses on distant faces. |
| Police and imprisonment | Have a guard pursue, arrest and carry a suspect to a free cell. Reload during custody, then verify release and return to duty. |
| Base raids | Trigger a faction reprisal against an occupied Kenshi outpost. Check arrival, demands where applicable, assault and withdrawal. Repeat with the only player on another face at matching coordinates and verify the empty base stays inactive. |

Repeat with [travelling squads](planet.md#travelling-squads) unloading and returning. Keep
the same actors and their state through combat, separation, capture and death.

## Demo acceptance

Board at the Hub, fly over Kenshi and out to sea, cross from +Y to +X, skim grassland and woodland,
follow a canyon and land in a clearing. Disembark, walk and place a first outpost building.
Record the actual flight with a continuous camera. Ocean footage can be sped up. Keep the crossing
at normal speed so terrain swaps, camera jumps and crew movement are visible for review.

## Fly the route

**Observed** in a Vulkan Wanderer session. [`./planet.sh --zeppelin`](../planet.sh) builds the
scout in an isolated installation and starts it at the Hub. Requires Node.js, the .NET SDK and
the [Mars crop](planet.md#local-planetary-client). Rebuild the Release client after engine edits.
The mod supports [saving a flight](../mods/Zeppelin/README.md#saving-a-flight) in local play.

For Gallowmaws and Stegodigrades near the landing pad, use [`./planet.sh --zeppelin --wildlife`](../Worm/README.md#mars-landing-demo).
Use `--gallowmaw` in place of `--wildlife` for worms alone.

**Verified** by [PlanetFlightTests](../tests/Meitou.Tests/Simulation/PlanetFlightTests.cs).
On the surveyed crop, the following route takes the pilot and gunner from the Hub to the woodland
and a nearby clearing. The installed regression runs the mod with the original building collision,
terrain and vegetation, open walking floors and no NPC population. It skips unless both
`MEITOU_MARS` and `MEITOU_PLANET_CLIMATE` point to the surveyed TIFF and matching class grid.
The flat terrain case checks both directions and the separation of the two crew stations at the seam.

1. Select the pilot and optional gunner beside the hatch. Run `zeppelin board`, then `zeppelin up`.
   Let the simulation advance between commands. Use `zeppelin` to check the phase and position.
2. Once flying, keep the pilot selected and run `zeppelin fly mars -79884 57024`. Wait for
   `Hovering`. The craft follows the route across the ocean without a new order at the seam.
   This site blocks landing.
3. Run `zeppelin fly mars -80100 57024` and wait for the next hover. Run `zeppelin land`.
   When parked, use `zeppelin leave`. See [scout controls](../mods/Zeppelin/README.md#flying).

**Observed** on Vulkan in one populated Wanderer session on the single crop. At the Hub, spawn a gunner
beside the pilot and load one supplied building material into the hold. Following the route above without
teleports, all 538 scout samples through landing retained both crew, the cargo stack and 300 HP.
At Z 65431 the scout crossed onto +X. The pilot stayed in focus through 125 consecutive ticks.

**Observed** in the same session. Unload the material after landing and disembark. Order the pilot
toward (−80084, 57089) and place a torch post (`5437-new_furniture_otto.mod`) at (−80074, 57092).
The pilot completed it using the delivered material. Quickload restored both crew and the finished post.
The [scout respawned](../mods/Zeppelin/README.md) near the pilot.

## Offscreen filming

Run `tools/planet-record.sh artifacts/take-01` with a new capture directory
and the mixed wildlife assets. Find the [control port](agent-playtest.md#4-the-control-channel) in its `game.log`. It starts paused with the squad selected. Use `hud hide`, `camera focus c:0.0`
and the flight commands above. Let streaming settle before the first screenshot. At 30 fps pair each
`step 1` with a `screenshot` and wait for the saved frame before issuing the next pair. Use `quit` to close.

**Observed** on Vulkan with a GTX 1080 Ti. The temporary profile uses Extreme at native 1280×720 with TAA,
full-resolution GTAO and 8× reflection samples. The device lacks inline ray queries.
The launcher retains caches and discards the session profile on exit. This mode omits ordinary town and wild
NPC spawns. It exercises the crew, demo wildlife and collision geometry separately from populated gameplay.

**Observed** in [CameraSync](../src/Meitou.Game/Host/CameraSync.cs) and [WorldWeather](../src/Meitou.Game/Rendering/Sky/WorldWeather.cs).
A paused control step updates the chart before the next command. The chase camera uses the tracked pilot's
height on the crossing frame. Within the home coast band, the camera target's distance from the edge
scales rendered weather toward clear ocean, including particles still in flight. The home schedule continues.
On generated terrain a camera pivot interpolated over an edge samples the neighbouring chart's
climate and rotates the prevailing wind back into the view frame.

**Observed** in a staged Vulkan Wanderer session on the coordinated charts. Spawn near X 142712,
Z 57024 on +Y, board two crew and transfer one building material to the hold. Fly toward +X
(−79884, 57024) and then back toward +Y (142670, 57024). At Z 59560 the scout and pilot stayed
in view across both 100-frame samples at one tick per frame. With [coastal lighting](render-water.md#planetary-crossings),
the mean grayscale level of consecutive frames across the switch differed by 0.2/255 in both directions
at 320×180. The loaded scout also reached
+Y (147370, 147370) and crossed
near the corner toward +X (−146975, 147350) at automatic ocean cruise height.

**Observed** in a staged single-crop Vulkan flight at Z 65430. With the pilot in focus, the
[projected shoreline](render-terrain.md#planetary-gameplay-window) stayed in place on both crossings.
At 1280×720 the mean absolute grayscale change across the switch in the left coast area
(112×148 at 0,80) was 0.76/255 outbound and 4.29/255 looking toward land on return.
Fine cliff shading still shifted on return. Each direction covered 75 consecutive ticks with two crew,
one cargo stack and 300 HP.

## Remaining demo checks

1. **Flight rehearsal.** Check tree clearance along the canyon and landing near buildings. Inspect terrain edits and
   distant shore transitions from altitude on Vulkan and Metal.
2. **Continuous view.** Check [terrain materials](render-terrain.md#planetary-gameplay-window), reflections and foliage through the
   handoff. Measure live frame times with the loaded scout on a cold approach in both directions.
3. **Capture.** Rehearse the whole route with two crew. Record a repeatable chase-camera pass
   and verify the landing and first build in the same session. Let terrain, foliage and exposure
   settle before recording. Start on a fully lit shot of the scout with no fade-in. Decode frame
   zero of the exported MP4 and check the first half-second for a dark opening before sharing.
   Run [`tools/check-demo-opening.sh video.mp4`](../tools/check-demo-opening.sh) to flag black
   frames or a large rise in brightness for visual review.

### First Mars flight corridor

**Observed** on the [MOLA crop](planet.md#local-planetary-client) with
[landing.cjs](../tools/MarsTerrain/landing.cjs). Along Z 57024, the first west-to-east height
sample above sea level is at X −97992. The first 32 climate cells from this shore include grassland, water
and woodland. The landing search picks cell (235, 710) on a grassland–woodland boundary near
X −79884, Z 57024.

**Observed** in the single-world Vulkan client after a swimming
crossing and teleport to this site. The ground view shows shrubs and grass between groves of tall
trees.

## Full gameplay beyond the demo

The first end-to-end target is a self-sufficient Mars outpost. Gather local resources, keep workers
fed and machines supplied, leave for Kenshi, save, reload and return to the same working settlement.
Use the [simulation checks](planet.md#jobs-combat-and-saves) and [resources and weather](planet.md#biomes-weather-and-resources)
as the baseline.

| Area | Completion check |
|---|---|
| Survival and production | Mine [visible deposits](planet.md#biomes-weather-and-resources) and sustain the [bakery](planet.md#jobs-combat-and-saves) while working a second settlement. Repeat with populated Kenshi through harvest. |
| Items and jobs | Preserve the face of dropped items and fixtures. Exercise pickup, looting, rescue, carry jobs, offers, kidnapping and production errands across seams. |
| NPC simulation and town life | Complete the [town gameplay checks](#town-gameplay) in populated Kenshi. Keep home populations on +Y. |
| Interactions and combat | Check [doors, locks, first aid, stealth, crime](planet.md#jobs-combat-and-saves), hostility and fleeing on each face. Verify moving obstacles, targeting and projectile impacts across seams. |
| Rendering | Check [projected terrain](render-terrain.md#planetary-gameplay-window) at flight height. Measure cold crossings, grass redraw, weather and [building shadows](render-objects.md#fade-in) on both backends. |
| Navigation and views | Verify [long trips and camera tracking](planet.md#jobs-combat-and-saves), picking across seams and [terrain and vegetation streaming](render-terrain.md#planetary-gameplay-window) when switching squads. |
| Persistence | Round-trip [settlements on replacement terrain](planet.md#jobs-combat-and-saves) and [airborne craft with crew and cargo](../mods/Zeppelin/README.md#saving-a-flight). Check slopes, flooding, attachments and projectile expiry. |
| Multiplayer | Check [two Vulkan clients](planet.md#single-world-simulation) on separate faces, shared construction and reconnect. Inspect frame continuity during live crossings on both screens. |
