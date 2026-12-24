# Rope

Single-player Meitou code mod, API 10. Extract the `Rope` folder into the Kenshi install's `mods` folder,
enable `Rope.mod` in Meitou and restart. Use a separate save when trying a code mod.

- Select a character carrying Fabrics. Hold right-click on that same character and choose **Make rope**.
  One Fabrics makes one reusable coil. Leave a free 4×4 space.
- Drag the rope into a person's **armour** slot to tie them. Clear that slot first. Picking up loose rope leaves you free.
  To use the shortcut, stand within 25 world units of an unconscious NPC or another squad member on the ground.
  Hold right-click on them and choose **Tie up**. This equips the rope only if their armour slot is empty.
- Pick up and put down the captive as usual. The rope stays on through carrying, waking and saving.
  On the ground they lie face down, arms at their sides. During a shoulder carry the crossed wraps follow the torso,
  with separate coils on each wrist and ankle. A backpack may obscure the bands. The wraps use
  two sizes and may intersect bulky gear or unusual body shapes.
- While carrying someone, use **Put in Bed** on a free bed or **Put in** on a prisoner cage.
  A tied sleeper stays prone after waking and can be picked up again. A tied prisoner kneels.
  Untying removes the rope and leaves the cage lock alone.
- Select a nearby helper and choose **Untie**, or select the captive and choose **Untie yourself**.
  Attempts repeat while eligible. Awake NPCs try automatically. The successful worker gets the rope,
  dropping it at the captive's feet if their inventory is full. Loading restarts NPC attempts and clears player attempts.

| Action | Lockpicking difficulty | Seconds per roll |
| --- | ---: | ---: |
| Untie someone else | 20 | 5 |
| Untie yourself | 50 | 10 |

**Observed** in a Meitou Freedom Seekers playthrough with the mod enabled. A tied squad member stayed prone
under a move order, after reloading and after being put down. Quickloading restored both the bed and cage poses.
A helper untied the sleeper. A prisoner who untied herself remained locked inside.

## Build from the repository root

With .NET 11 and Python 3, run `dotnet build src/Meitou.Game -c Release` then
`bash mods/Rope/build.sh /path/to/mods/Rope`. Set `MEITOU_BIN` to an absolute directory for a different game build.
The build generates the loose coil, body bands and wrist wraps from `coil.py`. No Blender installation is needed.
