# Zeppelin flight prototype

Extract into the Kenshi mods directory so `mods/Zeppelin/meitou.json` sits beside `Zeppelin.mod`.
Enable Zeppelin in Meitou's mod list and restart. Requires the planetary client with code-mod API 10 and `PlanetCarrierSnapshot`.
Use a disposable single-player game. Keep the same terrain and the Zeppelin mod enabled when [reloading](#saving-a-flight).

## Flying

**Observed** in Flight, Crew and ScoutPlacement. Open the console with Insert. Run `zeppelin` for the craft's
position, crew, HP, glide time, propeller angle in radians and last result. Commands apply on a simulation tick. Unpause to see motion.

1. Select one or two characters by the hatch, within four metres. Run `zeppelin board`. The first available
   character takes the helm and the second stands at the bow.
2. Optionally use `zeppelin mount` or `zeppelin remove` while parked. The second crew member operates the separate
   crossbow automatically when a hostile is in range and arc. Changing equipment spends no resources.
3. Run `zeppelin up`. After the hatch closes and the scout rises 14 m, give the selected pilot a normal
   move order. The scout turns up to 45° per second before advancing. Use `zeppelin stop` to hover.
4. Run `zeppelin land` over dry, clear terrain. If blocked, move to another spot and retry.
   Run `zeppelin leave` once parked to release both crew.

The craft checks swept boxes against streamed collision, samples terrain, and checks for characters
under the gondola on descent. These conservative checks can reject tight spaces. When a turn is blocked,
order a move behind the craft to back away. An incapacitated pilot cannot steer. Single player only.

## Planetary flight

**Observed** in [Flight](Flight.cs) and [ScoutPlacement](ScoutPlacement.cs). Run
[`./planet.sh --zeppelin`](../../planet.sh) from this checkout with a current Release client.
With the pilot selected in flight, use `zeppelin fly mars X Z` or `zeppelin fly home X Z` with
integer destination coordinates. Normal move orders use the clicked chart. `zeppelin stop`
cancels a route. Arrival holds altitude until the pilot orders another move or landing.

**Observed** in Flight and ScoutPlacement. The scout looks up to 2592 units along the great circle
and plans a shallow climb to clear terrain, crowns and water by 90 units. Cruise lift eases
toward at most 16 units per simulation second. The scout waits three seconds above the planned
height before easing down at up to 6 units per second. A steep rise slows forward travel while
the scout gains height. Sweeps check the gondola and envelope separately. Pending collision
pauses travel. The scout can climb vertically at a blocked step if it has enough lift and clear
space above. A damaged scout at 150 HP or less loses lift instead. Flat games retain level flight.

**Observed** in ScoutState and Vulkan replays near Z 65430 in both directions. The hull, cargo
picks and both crew stations share one [carrier pose](../../docs/modding.md#carriers) per tick in
the view chart. The pilot anchors that pose while the skids are across the edge. Both crew stayed
at their markers during the ten ticks with pilot and skids on different charts.

**Verified** by [PlanetFlightTests](../../tests/Meitou.Tests/Simulation/PlanetFlightTests.cs)
and [MarsLandscapeTests](../../tests/Meitou.Tests/World/MarsLandscapeTests.cs). See the
[Hub to woodland route](../../docs/planet-gameplay.md#fly-the-route) for the landing approach.

## Saving a flight

**Observed** in the local client. Save normally, then launch with `./planet.sh --load <name> --zeppelin`.
Keep the whole save folder, including `meitou-mods`. Reloads during ascent, cruise and descent resumed
the manoeuvre. On Vulkan, a scout flying from the Hub toward Mars retained both crew, its mounted
crossbow and 273 HP. The pilot retrieved the saved building material in flight.
At 83 HP, a save with 8 seconds of glide remaining showed 7.83 seconds after five more ticks.

**Observed** in Flight and Crew. Version 1 stores the chart, pose, destination, launch site, motion,
damage, mount, crew and hold. Collision probes run again after loading. Lasting character IDs bind
the stations independently. A missing occupant leaves an empty seat. Older cargo arrays restore the
hold and use normal scout spawning. [Bolts already in flight](../../docs/planet.md#jobs-combat-and-saves)
expire on load.

## Cargo

**Observed** in Cargo and Flight. Select a character and right-click any canvas pannier or run `zeppelin cargo`.
All four open one 12 × 10 storage grid. Crew can use it in flight. Ground transfers require a nearby parked scout or wreck.
`zeppelin` reports occupied stacks. Cargo uses ContainerSave in the mod save sidecar. Keep that file with the save.

**Verified** by [PlanetFlightTests](../../tests/Meitou.Tests/Simulation/PlanetFlightTests.cs).
The parked scout's hold uses the craft's face. A boarded pilot can open and unload it on Mars.
A player on Kenshi at the same coordinates cannot open the hold, see its grid or take the contents.

**Observed** on Vulkan. With both crew aboard, a building material loaded on +Y could be withdrawn and
returned to the hold while hovering on +X. Rebuild the mod against the client with `Fixture.ContainerFace`.

**Verified** in a headless Vulkan Wanderer start with Meitou UI. A right-click on the forward bag opened storage.
The aft bag showed the deposited ammunition. The pilot retrieved it in flight. Reloading the parked save
without a GPU restored one stack. The wreck retained the full envelope.

## Damage

**Observed** in Hull and Flight. Bolts can strike the basket or balloon, including friendly fire. The mod
uses Harmony on ProjectileFlight.Step and CombatSystem.AimPoint. Ranged combatants targeting a crew
member from below aim at the basket. On the planet the hull centre is projected into the bolt's
launch frame, then the segment is rotated into the scout's local axes even across a face boundary.
An empty scout does not attract attacks on its own.

- 300 HP when intact. Damage slows travel. At 150 HP or less, altitude falls even when stopped.
- At 90 HP or less, steer toward clear ground and use `zeppelin land` within ten simulation seconds.
  After that, descent accelerates and steering stops. Zero HP skips the glide.
- A forced landing on a valid pad with HP remaining causes blunt injury. A blocked descent or zero HP
  wrecks the craft. The balloon keeps its full shape. Survivors are placed on nearby walkable ground, with the launch area as fallback.
- Use `zeppelin repair` while parked with a pilot or a character near the hatch. Repairs cost nothing.
  Wrecks cannot be repaired. `zeppelin damage N` applies 1–300 damage for manual playtesting.

**Verified** in isolated GPU-free Wanderer games. A ground crossbow shot reduced the parked hull from
300 to 259.3 HP. At 85 HP a scout descended, landed and refused launch until repaired. A blocked
descent wrecked another scout and released two injured crew. Propeller angle changed in flight and
stabilized after touchdown.

## Build

**Verified** with the .NET 11 SDK. Run `bash mods/Zeppelin/build.sh` from the checkout.
Set `MEITOU_BIN` to override the Debug client assembly directory. The default output is
`mods/Zeppelin/bin/Zeppelin`. Regenerate missing meshes with the [Blender generator](../../ZeppelinDesign/README.md).

**Verified** in a headless Vulkan Wanderer start with the Meitou UI and only Zeppelin enabled.
One pilot boarded. The native crossbow appeared on mount and disappeared on removal.
The scout rose, followed a move order, stopped near a wall, flew back, landed and released the pilot.

**Verified** in a GPU-free Wanderer start with a spawned ally and hostile. The scout turned to its destination.
The gunner tracked a moving target, fired, reloaded and fired again. Both crew left after landing.

**Verified** in a headless Vulkan Wanderer flight with two crew. The crossbow cleared the lowered bow rail when aimed
at a spawned ground target. After successive shots, the target's worst body part fell from full health to 18%.
