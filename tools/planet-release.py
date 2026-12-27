#!/usr/bin/env python3
"""Build Planet runtime packs locally, optionally publishing them with GitHub CLI."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import tempfile
import zipfile

ROOT = Path(__file__).resolve().parents[1]
REPO = "shi-yan/meitou-planet"
FACES = ("+X", "-X", "-Y", "-Z")
PACKS = ("planet-terrain.zip", "planet-mods.zip")
FILES = (*PACKS, "manifest.json", "SHA256SUMS")


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def archive(path, entries):
    """Stream the TIFFs with fixed ZIP timestamps so unchanged terrain keeps its hash."""
    print(f"Packing {path.name}", flush=True)
    with zipfile.ZipFile(path, "w") as output:
        for name, source in sorted(entries):
            if not source.stat().st_size:
                raise ValueError(f"Empty asset: {source}")

            info = zipfile.ZipInfo(name)
            info.compress_type = zipfile.ZIP_DEFLATED
            info.file_size = source.stat().st_size
            with source.open("rb") as data, output.open(info, "w") as dest:
                while chunk := data.read(1024 * 1024):
                    dest.write(chunk)

    if path.stat().st_size >= 2**31:
        raise ValueError(f"GitHub release asset too large: {path}")

    with zipfile.ZipFile(path) as packed:
        for name, source in entries:
            with packed.open(name) as entry:
                if hashlib.file_digest(entry, "sha256").hexdigest() != digest(source):
                    raise ValueError(f"Archive mismatch: {name}")

    return dict(name=path.name, bytes=path.stat().st_size, installedBytes=sum(p.stat().st_size for _, p in entries),
                files=len(entries), sha256=digest(path))


def terrain_files(stage):
    profile = Path(os.environ.get("XDG_DATA_HOME") or Path.home() / ".local/share") / "Meitou-Planet"
    profile = Path(os.environ.get("MEITOU_PLANET_PROFILE") or profile)
    terrain = Path(os.environ.get("MEITOU_PLANET_MARS") or profile / "terrain").resolve()
    climate = stage / "planet-climate"
    entries = []
    for face in FACES:
        source = terrain / f"{face}.tif"
        if source.stat().st_size != 536936610:
            raise ValueError(f"Expected a complete Mars explorer TIFF: {source}")
        entries.append((f"terrain/{source.name}", source))
        for suffix in (".raw", ".raw.wet"):
            grid = climate / (face + suffix)
            entries.append((f"planet-climate/{grid.name}", grid))

    subprocess.run([os.getenv("NODE", "node"), "tools/MarsTerrain/landing.cjs", terrain, climate, "--climate-only"],
                   cwd=ROOT, check=True)
    return entries


def mod_files(stage):
    mods = stage / "mods"
    env = os.environ.copy()
    env.setdefault("MEITOU_BIN", str(ROOT / "src/Meitou.Game/bin/Release/net11.0"))
    if not (Path(env["MEITOU_BIN"]) / "MeitouClient.dll").is_file():
        raise ValueError("Build the client first with dotnet build src/Meitou.Game -c Release")

    subprocess.run(["bash", "mods/Zeppelin/build.sh", mods / "Zeppelin"], cwd=ROOT, env=env, check=True)
    subprocess.run(["bash", "Worm/build.sh", "--landing", mods / "Gallowmaw", "--wildlife"], cwd=ROOT, env=env, check=True)
    return [(p.relative_to(stage).as_posix(), p) for p in mods.glob("*/*") if p.is_file()]


def build(tag, output):
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=output.parent) as temp:
        stage = Path(temp)
        dist = stage / "dist"
        dist.mkdir()
        terrain = terrain_files(stage)
        mods = mod_files(stage)
        packs = [archive(dist / PACKS[0], terrain), archive(dist / PACKS[1], mods)]
        manifest = dict(schemaVersion=1, tag=tag, repository=REPO, packages=packs)
        (dist / "manifest.json").write_text(json.dumps(manifest, indent=2) + "\n")
        (dist / "SHA256SUMS").write_text("".join(f"{digest(dist / f)}  {f}\n" for f in FILES[:-1]))
        dist.rename(output)

    print(output, flush=True)


def api(endpoint, *args):
    result = subprocess.check_output(["gh", "api", f"repos/{REPO}/{endpoint}", *args], text=True)
    return json.loads(result)


def check_assets(release, output):
    """Allow retries of an interrupted draft without replacing any uploaded files."""
    remaining = list(FILES)
    for asset in release["assets"]:
        name = asset["name"]
        if name not in remaining or asset["state"] != "uploaded":
            raise ValueError(f"Unexpected or incomplete release asset: {name}")
        if asset["size"] != (output / name).stat().st_size or asset.get("digest") != "sha256:" + digest(output / name):
            raise ValueError(f"GitHub checksum mismatch: {name}")
        remaining.remove(name)
    return remaining


def publish(tag, output):
    manifest = json.loads((output / "manifest.json").read_text())
    expected = "".join(f"{digest(output / f)}  {f}\n" for f in FILES[:-1])
    if (output / "SHA256SUMS").read_text() != expected or manifest["tag"] != tag or manifest["repository"] != REPO:
        raise ValueError("Local release files do not match their checksums or target.")
    if {p["name"]: p["sha256"] for p in manifest["packages"]} != {f: digest(output / f) for f in PACKS}:
        raise ValueError("Manifest does not match local ZIPs.")

    if any(ref["ref"] == f"refs/tags/{tag}" for ref in api(f"git/matching-refs/tags/{tag}")):
        raise ValueError(f"Tag {tag} already exists. Choose a new version.")

    title = f"Planet assets {tag.removeprefix('planet-assets-')}"
    draft = next((r for r in api("releases?per_page=100") if r["tag_name"] == tag), None)
    if draft is None:
        notes = """Runtime content for Meitou Planet. Requires a compatible Meitou client and a local Kenshi installation.

- **planet-terrain.zip** contains four processed Mars heightmaps and their climate grids.
- **planet-mods.zip** contains the Zeppelin, Gallowmaw and Stegodigrade mods, including compiled code.

Extract both archives into the same staging folder to get terrain/, planet-climate/ and mods/.
These are asset packs only. The development launcher still builds optional mods from source.
Use SHA256SUMS to verify the downloads. The source archives generated by GitHub omit the packs.

Terrain derived from [Mars Global Surveyor MOLA data](https://pds-geosciences.wustl.edu/mgs/urn-nasa-pds-mgs_mola_topography_derived/) (NASA / PDS)."""
        draft = api("releases", "-f", f"tag_name={tag}", "-f", f"name={title}", "-f", f"body={notes}",
                    "-f", "target_commitish=" + api("commits/main")["sha"], "-F", "draft=true")

    if not draft["draft"] or draft["name"] != title:
        raise ValueError(f"Refusing to modify existing release {tag}")

    endpoint = f"releases/{draft['id']}"
    for name in check_assets(draft, output):
        print(f"Uploading {name} to {REPO}", flush=True)
        subprocess.run(["gh", "release", "upload", tag, str(output / name), "--repo", REPO], check=True)

    if check_assets(api(endpoint), output):
        raise ValueError("Incomplete draft. Retry with --reuse --publish.")

    release = api(endpoint, "-X", "PATCH", "-F", "draft=false", "-f", "make_latest=false")
    if release["draft"] or check_assets(release, output):
        raise ValueError("Release verification failed.")
    print(release["html_url"])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("tag", help="Version tag, e.g. planet-assets-v1")
    parser.add_argument("--publish", action="store_true", help=f"Upload and publish to {REPO}")
    parser.add_argument("--reuse", action="store_true", help="Use an existing local build for this tag")
    args = parser.parse_args()
    if not re.fullmatch(r"planet-assets-v[0-9]+(?:\.[0-9]+)*", args.tag):
        parser.error("Expected planet-assets-v followed by a numeric version")

    output = ROOT / "artifacts" / args.tag
    if args.reuse:
        if not args.publish:
            parser.error("--reuse requires --publish")
    elif output.exists():
        parser.error(f"{output} already exists. Use --reuse --publish or a new version.")
    else:
        build(args.tag, output)

    if args.publish:
        publish(args.tag, output)


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, subprocess.CalledProcessError, zipfile.BadZipFile) as error:
        raise SystemExit(str(error))
