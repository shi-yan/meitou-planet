# Planet gameplay roadmap

The first milestone is a **continuous low flight from Kenshi to a vegetated Mars** using the
[Zeppelin scout](../mods/Zeppelin/README.md) in the [single-world client](planet.md#local-planetary-client).
Keep one clock, craft, crew and world throughout. Leave Mars free of seeded settlements, factions
and NPCs. The separate face servers, projected landing zones and scripted globe replay are references.

## Demo acceptance

Board at the Hub, fly over Kenshi and out to sea, cross from +Y to +X, skim grassland and woodland,
follow a canyon and land in a clearing. Disembark, walk and place a first outpost building.
Record the actual flight with a continuous camera. Ocean footage can be sped up. Keep the crossing
at normal speed so terrain swaps, camera jumps and crew movement are visible for review.

**Observed** in one no-GPU Faithful Wanderer session with only Zeppelin enabled. The Release client
loaded the API 10 mod built by [build.sh](../mods/Zeppelin/build.sh). One pilot boarded on +Y, rose
140 units, flew from Z 2932 to 3232 near X −50937, returned, landed and disembarked at 300 hull HP.
This checks piloted flight on Kenshi. The [walking crossing](planet.md#local-planetary-client)
is a separate check.

## Demo work in order

1. **Mars ground and climate.** Check the [streamed climate window](planet.md#local-planetary-client)
   along the flight corridor. Inspect distant ground and shore transitions from altitude.
2. **Vegetation.** Share tree obstacles with navigation and flight. Check stable placement across
   zone edges, revisits and terrain edits on Vulkan and Metal.
3. **Planetary scout.** Carry the face, heading and destination through flight, orders, crew
   placement, collision, picking and rendering. Keep pilot, gunner and cargo together. Fly both
   ways across the seam and land on +X. Check that actors and obstacles at identical coordinates
   on another face cannot board, block or hit the craft.
4. **Low flight.** Look ahead along the course and control climb and descent smoothly over land,
   sea and canopy. Check the basket and envelope during turns. Stop safely when clearance runs
   out. Keep manual hover, landing and exit checks.
5. **Continuous view.** Prefetch the destination terrain, materials and foliage before crossing.
   Transform camera and craft poses together. Inspect frame times and footage for missing ground,
   stale scenery, abrupt lighting changes or a jump in heading at the seam.
6. **Capture.** Rehearse the whole route with two crew. Record a repeatable chase-camera pass
   and verify the landing and first build in the same session. Let terrain, foliage and exposure
   settle before recording. Start on a fully lit shot of the scout with no fade-in. Decode frame
   zero of the exported MP4 and check the first half-second for a dark opening before sharing.
   Run [`tools/check-demo-opening.sh video.mp4`](../tools/check-demo-opening.sh) to flag black
   frames or a large rise in brightness for visual review.

**Observed** in [CameraSync](../src/Meitou.Game/Host/CameraSync.cs) and
[TerrainStreamer](../src/Meitou.Game/Rendering/Terrain/TerrainStreamer.cs). The client disables
home foliage away from +Y and requests a new terrain window after the view changes.
[Flight](../mods/Zeppelin/Flight.cs) keeps a local position and constant cruise altitude.
[ScoutPlacement](../mods/Zeppelin/ScoutPlacement.cs) samples the home walkability service.

### First Mars flight corridor

**Observed** on the [MOLA crop](planet.md#local-planetary-client) with
[landing.cjs](../tools/MarsTerrain/landing.cjs). Along Z 57024, the first west-to-east height
sample above sea level is at X −97992. The first 32 climate cells from this shore include grassland, water
and woodland. The landing search picks cell (235, 710) on a grassland–woodland boundary near
X −79884, Z 57024. **Observed** in the single-world Vulkan client after a swimming
crossing and teleport to this site. The ground view shows shrubs and grass between groves of tall
trees. Check canopy clearance with the scout before attempting the long flight.

## Full gameplay beyond the demo

Use the [simulation checks](planet.md#jobs-combat-and-saves) as the baseline. Keep these checks
separate from the recording milestone.

| Area | Completion check |
|---|---|
| Survival and production | Give Mars its own resource fields, mineable nodes and weather. Run a working outpost through water, farming, hauling, production and power while the player travels away. |
| Items and jobs | Preserve the face of dropped items and fixtures. Exercise pickup, looting, rescue, carry jobs, offers, kidnapping and production errands across seams. |
| NPC simulation | Keep home populations on +Y. Follow travelling squads through separation, combat, unloading, reactivation and death without duplicating actors. |
| Interactions and combat | Check doors, locks, first aid, stealth, crime, hostility and fleeing on each face. Verify moving obstacles, targeting and projectile impacts across seams. |
| Navigation and views | Verify long trips, picking, camera tracking and switching between distant squads. Check terrain and vegetation streaming with multiple occupied faces. |
| Persistence | Round-trip settlements, crew, cargo and craft through saves. Exercise replacement terrain under attached buildings, steep slopes and flooded sites. Define in-flight recovery for craft and projectiles. |
| Multiplayer | Run a dedicated world and two remote GPU clients on different faces. Verify map agreement, independent zone subscriptions, construction, crossings, save and reconnect. |
