#!/usr/bin/env python3
"""List compiler-resolved chart-local API uses without changing the checkout."""
import collections
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]
# Match declarations, then let Roslyn resolve aliases, overloads, lambdas and inferred types.
RULES = {
    "Meitou.Data/World/WorldLayout.cs": r"public static ZoneCoordinate ZoneOf\(",
    "Meitou.Simulation/SpatialGrid.cs": r"public void Query(?:Within)?<",
    "Meitou.Simulation/Walkability.cs": r"(?:float|bool|Vector[23]\??|PathResult|string\?) "
        r"(?:GroundHeight|TerrainHeight|WaterBed|FindPath|FloorNear|IsWalkable|LineOfSight|InteriorNear|Slide|TryStand|IsOnSurface)\(",
}


def instrument(src):
    for name, expected in [("CharacterTable.cs", 2), ("Construction/BuildingRegistry.cs", 4)]:
        file = src / "Meitou.Simulation" / name
        # Mark the actual accessors. Roslyn reports reads, object initializers and subsequent writes separately.
        marker = '[System.Obsolete("Chart-local coordinate", DiagnosticId = "PLANET001")] '
        count = 0

        def mark(match):
            nonlocal count
            body, hits = re.subn(r"\b(?=readonly get|set =>|init =>|(?:get|set|init);|(?<!readonly )get =>)", marker, match[0])
            count += hits
            return body

        text = re.sub(r"public Vector3 Position\s*\{[^{}]*\}", mark, file.read_text())
        if count != expected:
            raise RuntimeError(f"Position accessors changed in {name}")
        file.write_text(text)

    for relative, rule in RULES.items():
        file = src / relative
        body = file.read_text()
        marker = '    [System.Obsolete("Chart-local coordinate", DiagnosticId = "PLANET001")] '
        body, count = re.subn(r"^    (?=" + rule + ")", marker, body, flags=re.M)
        if not count:
            raise RuntimeError(f"Declaration no longer matched in {relative}")
        file.write_text(body)


def run(work):
    for directory in ["src", "analyzers"]:
        shutil.copytree(ROOT / directory, work / directory, ignore=shutil.ignore_patterns("obj", "bin"))
    for item in ["Directory.Build.props", "Directory.Build.targets", ".editorconfig", "global.json", "assets"]:
        (work / item).symlink_to(ROOT / item)
    instrument(work / "src")
    dotnet = shutil.which("dotnet") or Path.home() / ".dotnet/dotnet"
    command = [dotnet, "build", "src/Meitou.Game", "-c", "Release", "--disable-build-servers",
               "-m:1", "-p:RunAnalyzers=false", "-p:CopyLocalLockFileAssemblies=false", "-p:NuGetAudit=false", "-p:WarningsNotAsErrors=PLANET001", "-clp:NoSummary"]
    hits = set()
    with subprocess.Popen(command, cwd=work, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True) as proc:
        for line in proc.stdout:
            if "warning PLANET001:" in line:
                hits.add(line.removeprefix(str(work) + os.sep).split(" [")[0].strip())
            else:
                print(line.rstrip(), file=sys.stderr)
        if proc.wait():
            raise SystemExit("Audit compilation failed. No complete inventory.")
    if not hits:
        raise SystemExit("No coordinate diagnostics emitted.")
    for line in sorted(hits):
        print(line)
    print(f"{len(hits)} references to review, grouped by directory", file=sys.stderr)
    counts = collections.Counter(str(Path(line.split("(")[0]).parent) for line in hits)
    for folder, total in counts.most_common():
        print(f"{total:5} {folder}", file=sys.stderr)


if __name__ == "__main__":
    scratch = ROOT / "artifacts"
    scratch.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="meitou-audit-", dir=scratch) as directory:
        os.environ["TMPDIR"] = directory
        run(Path(directory))
