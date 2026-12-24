# Mars terrain explorer

Run `bash tools/MarsTerrain/build.sh /absolute/output/folder` with Bash, curl and Python 3.
Open the resulting `index.html` alongside its scripts in a modern browser. Once built, it works offline.
Keep the generated data and exports outside the repository and the Kenshi installation.

[NASA PDS MOLA MEGDR](https://pds-geosciences.wustl.edu/missions/mgs/megdr.html) topography is signed big-endian metres.
The [global grid](https://pds-geosciences.wustl.edu/mgs/urn-nasa-pds-mgs_mola_topography_derived/meg016/megt90n000eb.xml)
has 16 samples per degree. Crops entirely within 0–44° S and 270–360° E use the
[regional grid](https://pds-geosciences.wustl.edu/mgs/urn-nasa-pds-mgs_mola_topography_derived/meg128/megt00n270hb.xml)
at 128 samples per degree. Crop width uses centre-latitude longitude correction. Distortion grows near poles.

Pick a region or drag the map. Set the waterline again after moving to a different elevation range.
The 38% button estimates a percentile before coastal fade. Fade lowers the entire perimeter toward zero.
Slope highlights sampled gradients above Meitou’s 40° terrain threshold. Routes require in-game checks.

PNG saves the preview. TIFF exports a bilinearly resampled [heightmap](../../docs/formats/terrain.md)
with sea level at 100 and heights capped at 9800. It contains no biomes, navigation, towns or population.
[PlanetCircuit](../../mods/PlanetCircuit/README.md#choose-the-continents) accepts the TIFF as its +X face.

For the initial Valles crop, run `node tools/MarsTerrain/export.cjs /absolute/output/folder` after building.
It writes Valles.tif and two 1600² RGBA previews. Use a fresh folder or move the previous TIFF first.
