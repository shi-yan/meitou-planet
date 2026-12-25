# Mars terrain explorer

Run `bash tools/MarsTerrain/build.sh /absolute/output/folder` with Bash, curl and Python 3.
Open the generated `index.html` alongside its scripts. Keep the folder and exports outside the repo and game installation.

## High-resolution data

The offline build embeds the [16 samples/degree global grid](https://pds-geosciences.wustl.edu/mgs/urn-nasa-pds-mgs_mola_topography_derived/meg016/megt90n000eb.xml)
and two [128 samples/degree MOLA tiles](https://pds-geosciences.wustl.edu/mgs/urn-nasa-pds-mgs_mola_topography_derived/meg128/)
covering 0–44° S, 180–360° E. Add `--all` to download all 16 high-resolution tiles (about 2 GiB, 88° S to 88° N).

Select additional `megt…hb.img` files together in the tile picker. Alternatively, serve the output with
`python3 -m http.server 8000 --bind 127.0.0.1 --directory /absolute/output/folder` and open
[localhost](http://127.0.0.1:8000/) to load adjacent tiles on demand. Use a dedicated output directory.
The explorer lists missing tiles and asks before exporting a 16 samples/degree fallback.

## Continents

Drag either map. Each face uses the chosen latitude span, with longitude corrected at the centre latitude.
Distortion increases near the poles. The 38% button estimates a waterline before coastal fade.
**Natural coastline** lowers a continuous rim around the whole crop, leaving shared edges intact.
A positive fade reserves the outer 12% of the fade width for open water regardless of the waterline.
Change the seed to vary bays and headlands, or select a rounded or rectangular fade. Zero fade preserves the source edges.
Slope highlights gradients over 40°. Check routes in game.

PNG saves the continuous preview. Export individual [TIFFs](../../docs/formats/terrain.md) or choose **All faces to folder**
in browsers supporting directory writes. Each is 16,385², 16-bit, about 512 MiB, with sea at 100 and heights capped at 9800.
Single-face +X retains its original orientation. Multi-face exports follow [PlanetSurface](../../src/Meitou.Data/World/PlanetSurface.cs)
with north toward +Z. **Verified** against the Tharsis TIFFs by comparing all 16,385 samples on each seam.
The last columns of +X and −Y match in reverse row order, as do the first columns of −Y and −X.
Keep coordinated sets separate from single-map exports.

For the same default Tharsis crop, run `node tools/MarsTerrain/export.cjs /absolute/output/folder --continent`
after building. It writes three TIFFs and two 4800 × 1600 RGBA previews. Omit `--continent` for the single Valles
TIFF and two 1600² previews. Move previous TIFFs first.

## Planet folder

Build with `--all`, then run both `--continent` and `--south` exports. Elysium uses the 128 samples/degree
tiles `megt44n090hb.img` and `megt88n090hb.img`. When opening the explorer offline, select both for the **Elysium · South island** preset.

For the [planet client](../../docs/planet.md), put these files in the profile’s `terrain/` directory
(default `~/.local/share/Meitou-Planet/terrain/` on Linux). Run `./planet.sh` after rebuilding Release.
The launcher regenerates 1024² biome and moisture grids in `planet-climate/` for each face.

| Export | Folder name |
| --- | --- |
| Tharsis-+X.tif | +X.tif |
| Tharsis--Y.tif | -Y.tif |
| Tharsis--X.tif | -X.tif |
| Elysium--Z.tif | -Z.tif |

Keep all three Tharsis charts from one export. The south island occupies −Z alone, with open water on all four sides.
