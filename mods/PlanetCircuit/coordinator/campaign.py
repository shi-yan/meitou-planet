"""Serialise native face handoffs for one shared PlanetCircuit party on Linux."""
import argparse
import fcntl
import hashlib
import json
import os
from pathlib import Path
import re
import socket
import subprocess
import tempfile
import time
import uuid

MOD = Path(__file__).resolve().parents[1]
REPO = MOD.parents[1]
FACES = {"mars": "PositiveX", "kenshi": "PositiveY"}


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def fingerprint(folder):
    files = sorted(p for p in folder.rglob("*") if p.is_file())
    hashes = [(str(p.relative_to(folder)), digest(p)) for p in files]
    return hashlib.sha256(json.dumps(hashes).encode()).hexdigest()


def check(condition, message):
    if not condition:
        raise RuntimeError(message)


def clock(data):
    return tuple(data[key] for key in ("Day", "Hour", "Minute"))


def identities(data):
    ids = sorted(c["id"] for c in data["party"])
    check(ids and len(set(ids)) == len(ids), "Empty party or duplicate identity")
    return ids


def verify(previous, current, arrival=False):
    check(clock(current) >= clock(previous), "Stale campaign clock")
    check(identities(current) == identities(previous), "Party membership changed")
    if arrival:
        check(previous["party"] == current["party"] and previous["money"] == current["money"],
              "Arrival changed character data, inventory or funds")


def wait(predicate, label, seconds=240):
    end = time.monotonic() + seconds
    while time.monotonic() < end:
        if result := predicate():
            return result
        time.sleep(.2)
    raise TimeoutError(label)


def running(profile):
    if not profile.exists():
        return False
    with (profile / "active.lock").open("a") as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            return False
        except BlockingIOError:
            return True


class Session:
    def __init__(self, face, control, process=None):
        self.face = face
        self.control = Path(control)
        self.process = process

    def endpoint(self):
        if self.process and self.process.poll() is not None:
            raise RuntimeError(f"Game exited ({self.process.returncode}), see {self.control}")
        log = (self.control / "game.log").read_bytes()
        match = re.search(rb"control +listening on 127\.0\.0\.1:(\d+)", log)
        if match:
            return "127.0.0.1", int(match[1])

    def command(self, command):
        n = time.time_ns()
        loading = command.startswith("quickload ")
        reply = None
        with socket.create_connection(wait(self.endpoint, "Control socket unavailable"), 240) as sock:
            sock.sendall(f"{n} {command}\n".encode())
            with sock.makefile("rb") as stream:
                for line in stream:
                    message = json.loads(line)
                    if message.get("event") == "loaded" and not message["data"]["loaded"]:
                        loading = False
                    if message.get("id") == n:
                        check(message["ok"], str(message))
                        reply = message
                    if reply and not loading:
                        return reply["data"].get("text", "")
        raise RuntimeError(f"Disconnected during {command}, see {self.control}")

    def pause(self):
        self.command("wait-for screen=world timeout=220")
        if self.process:
            # A new Wanderer receives its persistent identity on the first slow simulation tick.
            wait(lambda: self.command("planet-party").startswith(FACES[self.face] + " ready "), "Party not ready", 15)
        self.command("speed 0")
        fields = self.command("planet-party").split()
        check(len(fields) == 3 and fields[:2] == [FACES[self.face], "ready"], f"Party unavailable: {fields}")
        return sorted(fields[2].split(","))


class Campaign:
    def __init__(self, root, terrain, tool, headless):
        self.root = root
        self.journal = root / "campaign.json"
        self.tool = tool
        self.headless = headless
        self.state = json.loads(self.journal.read_text()) if self.journal.exists() else {
            "terrain": terrain, "revision": 0, "saves": {}, "owner": None, "session": None}
        check(self.state["terrain"] == terrain, "Campaign belongs to a different Mars map")

    def commit(self, **changes):
        state = dict(self.state, revision=self.state["revision"] + 1, **changes)
        path = self.journal.with_suffix(".tmp")
        with path.open("w") as output:
            json.dump(state, output, indent=2)
            output.flush()
            os.fsync(output.fileno())
        path.replace(self.journal)
        self.state = state

    def profile(self, face):
        return self.root / "worlds" / FACES[face]

    def folder(self, face):
        return self.profile(face) / "save" / ("planet-" + uuid.uuid4().hex)

    def transfer(self, *paths):
        sdk = Path(os.environ.get("DOTNET_ROOT", Path.home() / ".dotnet"))
        return json.loads(subprocess.check_output([sdk / "dotnet", self.tool, *paths]))

    def checkpoint(self, session):
        ids = session.pause()
        path = self.folder(session.face)
        result = session.command("quicksave " + path.name)
        check(result == "save queued: " + str(path), result)
        wait(lambda: (path / "quick.save").exists(), result)
        data = self.transfer(path)
        check(identities(data) == ids, "Saved party differs from live party")
        return dict(name=path.name, hash=fingerprint(path), data=data)

    def saved(self, face):
        entry = self.state["saves"][face]
        path = self.profile(face) / "save" / entry["name"]
        check(fingerprint(path) == entry["hash"], f"Checkpoint changed on {face}")
        return path

    def park(self):
        face = self.state["owner"]
        control = self.state["session"]
        check(control and face and running(self.profile(face)), "No active party")
        session = Session(face, control)
        self.saved(face)
        entry = self.checkpoint(session)
        verify(self.state["saves"][face]["data"], entry["data"])
        self.commit(saves={**self.state["saves"], face: entry}, session=None)
        session.command("quit")
        wait(lambda: not running(self.profile(face)), "Waiting for departure")

    def launch(self, face, save):
        control = self.root / ("session-" + uuid.uuid4().hex)
        control.mkdir()
        self.commit(pending=face, session=None, pending_control=str(control))
        args = ["bash", MOD / "face.sh", face]
        if save:
            args.extend(["--load", save])
        if self.headless:
            args.extend(["--headless", "--fps-limit", "24", "--texture-quality", "0",
                         "--character-texture-quality", "0", "--terrain-texture-quality", "0",
                         "--render-scale", "native", "--anisotropy", "16", "--shadow-quality", "2",
                         "--shadow-filter", "2", "--shadow-range", "12000", "--terrain-error", "4"])
        with (control / "game.log").open("a") as log, (control / "errors.log").open("a") as errors:
            process = subprocess.Popen(args, cwd=REPO, start_new_session=True, stdin=subprocess.DEVNULL,
                                       stdout=log, stderr=errors)
        return Session(face, control, process)

    def activate(self, face):
        owner = self.state["owner"]
        source = self.saved(owner) if owner else None
        previous = self.state["saves"][owner]["data"] if owner else None

        def merge(local):
            arrival = self.folder(face)
            verify(previous, self.transfer(source, local, arrival), arrival=True)
            return arrival

        save = source if owner == face else None
        if face != owner and face in self.state["saves"]:
            save = merge(self.saved(face))
        session = self.launch(face, save)
        try:
            if owner and not save:
                template = self.checkpoint(session)
                arrival = merge(self.profile(face) / "save" / template["name"])
                result = session.command("quickload " + arrival.name)
                check(result == "load queued: " + str(arrival), result)

            entry = self.checkpoint(session)
            if previous:
                verify(previous, entry["data"], arrival=True)
            self.commit(owner=face, pending=None, pending_control=None, session=str(session.control),
                        saves={**self.state["saves"], face: entry})
        except Exception:
            if running(self.profile(face)) and session.process.poll() is None:
                session.command("quit")
            raise
        session.command("speed 1")

    def run(self, action, face=None, revision=None):
        owner = self.state["owner"]
        check(revision is None or revision == self.state["revision"], "Stale revision")
        if action == "status":
            return
        if action == "travel":
            check(owner and face != owner, "Missing departure or duplicate destination")
            check(not running(self.profile(face)), "Destination busy")
            if face in self.state["saves"]:
                self.saved(face)
            if self.state["session"]:
                self.park()
        elif action == "park":
            return self.park()
        elif action == "resume":
            check(owner, "No campaign to resume")
            face = owner
        else:
            check(not owner, "Campaign already started")
        check(not any(running(self.profile(f)) for f in FACES), "Close the active campaign first")
        self.activate(face)


def select_map():
    maps = [Path(os.environ["MEITOU_MARS"])] if "MEITOU_MARS" in os.environ else list(REPO.glob("Mars-*.tif"))
    check(len(maps) == 1, "Choose one Mars TIFF with MEITOU_MARS")
    os.environ["MEITOU_MARS"] = str(maps[0].resolve())
    return digest(maps[0])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=["start", "travel", "park", "resume", "status"])
    parser.add_argument("face", nargs="?", choices=FACES)
    parser.add_argument("--revision", type=int)
    parser.add_argument("--headless", action="store_true")
    args = parser.parse_args()
    if bool(args.face) != (args.action in ("start", "travel")):
        parser.error("Supply a face only for start or travel")

    terrain = select_map()
    home = Path(os.environ.get("XDG_DATA_HOME", Path.home() / ".local/share"))
    root = Path(os.environ.get("MEITOU_CAMPAIGN", home / "Meitou-PlanetCircuit-Campaigns" / terrain)).resolve()
    root.mkdir(parents=True, exist_ok=True, mode=0o700)
    os.environ["MEITOU_CAMPAIGN"] = str(root)
    with (root / "campaign.lock").open("a") as lock, tempfile.TemporaryDirectory() as build:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        campaign = Campaign(root, terrain, Path(build) / "Transfer.dll", args.headless)
        if args.action != "status":
            subprocess.run(["bash", MOD / "coordinator/build.sh", build], check=True)
        campaign.run(args.action, args.face, args.revision)
        print(json.dumps(dict(campaign.state, running=[f for f in FACES if running(campaign.profile(f))]), indent=2))


if __name__ == "__main__":
    main()
