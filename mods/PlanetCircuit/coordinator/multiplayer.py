"""Run the two PlanetCircuit dedicated servers together on one Linux machine."""
import argparse
import base64
from contextlib import ExitStack
import fcntl
import http.client
import json
import os
from pathlib import Path
import re
import secrets
import signal
import socket
import subprocess
import tempfile
import time
import uuid

from campaign import FACES, MOD, REPO, check, fingerprint, running, select_map

LOCAL = "127.0.0.1"


def publish(path, text):
    tmp = path.with_suffix(".tmp")
    with tmp.open("w") as stream:
        stream.write(text)
        stream.flush()
        os.fsync(stream.fileno())
    tmp.replace(path)


def minutes(status):
    hours, minute = map(int, status["clock"].split(":"))
    return status["day"] * 1440 + hours * 60 + minute


def speeds(states):
    # The status clock rounds down to a minute. Ignore that uncertainty, ease small leads and stop runaway drift.
    oldest = min(map(minutes, states.values()))
    result = {}
    for face, state in states.items():
        lead = minutes(state) - oldest
        result[face] = "pause" if lead > 3 else "0.75" if lead > 1 else "1"
    return result


def routes(old, assignments):
    players = dict(old)
    for spec in assignments:
        face, _, name = spec.partition(":")
        check(face in FACES and re.fullmatch(r"[A-Za-z0-9_-]{1,32}", name), "Expected face:player")
        check(players.setdefault(name, face) == face, f"{name} already has a home face")
    return players


def profile(root, face):
    return root / "servers/worlds" / FACES[face]


def native(tool, *args):
    sdk = Path(os.environ.get("DOTNET_ROOT", Path.home() / ".dotnet"))
    return subprocess.check_output([sdk / "dotnet", tool, *args], text=True).strip()


def allowlists(root, players, known, tool):
    identities = {}
    for name in players:
        path = root / "clients" / name / "worlds" / FACES[players[name]] / "multiplayer/player.key"
        path.parent.mkdir(parents=True, exist_ok=True)
        check(name not in known or path.is_file(), f"Missing saved key for {name}")
        key = native(tool, "identity", path)
        check(known.get(name, key) == key and key not in identities.values(), "Changed or duplicated player key")
        identities[name] = key
    for face in FACES:
        folder = profile(root, face) / "multiplayer"
        folder.mkdir(parents=True, exist_ok=True)
        publish(folder / "allowlist.txt", "".join(k + "\n" for n, k in identities.items() if players[n] == face))
    return identities


def saves(root, generation):
    return {face: profile(root, face) / "save" / generation for face in FACES}


def restore(root, state):
    if "generation" not in state:
        return {}
    paths = saves(root, state["generation"])
    for face, path in paths.items():
        check(path.is_dir() and fingerprint(path) == state["hashes"][face], f"Damaged {face} checkpoint")
    return paths


class Server:
    def __init__(self, root, face, port, save):
        self.face = face
        self.port = port
        self.speed = None
        password = secrets.token_urlsafe(32)
        auth = base64.b64encode(("admin:" + password).encode()).decode()
        self.headers = {"Authorization": "Basic " + auth, "Content-Type": "application/json", "X-Meitou": "admin"}
        self.log = root / (face + ".log")
        args = ["bash", MOD / "face.sh", face, "--server", "--no-gpu", "--listen", str(port),
                "--listen-bind", LOCAL, "--transport", "tcp", "--admin-bind", LOCAL, "--admin-port", str(port + 2),
                "--no-steam-online", "--nav-prebake", "none", "--player-mode", "clans", "--pause-when-empty"]
        if save:
            args.extend(["--load", save])
        env = dict(os.environ, MEITOU_CAMPAIGN=str(root / "servers"), MEITOU_ADMIN_PASSWORD=password,
                   MEITOU_HOST_TOKEN="", DOTNET_PROCESSOR_COUNT="4")
        with self.log.open("w") as log:
            self.process = subprocess.Popen(args, env=env, cwd=REPO, stdout=log, stderr=subprocess.STDOUT,
                                            start_new_session=True, stdin=subprocess.DEVNULL)

    def command(self, line):
        check(self.process.poll() is None, f"{self.face} exited, see {self.log}")
        conn = http.client.HTTPConnection(LOCAL, self.port + 2, timeout=60)
        try:
            conn.request("POST", "/api/rcon", json.dumps(line), self.headers)
            response = conn.getresponse()
            result = response.read().decode()
            check(response.status == 200 and not result.startswith("error:"), f"{self.face} {line}: {result}")
            return result
        finally:
            conn.close()

    def pace(self, speed):
        if self.speed != speed:
            check(self.command("speed " + speed).startswith("speed:"), "Clock command failed")
            self.speed = speed

    def close(self):
        if self.process.poll() is not None:
            return
        try:
            self.command("stop")
            self.process.wait(timeout=30)
        except (OSError, RuntimeError, http.client.HTTPException, subprocess.TimeoutExpired):
            if self.process.poll() is None:
                os.killpg(self.process.pid, signal.SIGTERM)
                self.process.wait(timeout=15)


def sync(servers):
    states = {face: json.loads(server.command("status --json")) for face, server in servers.items()}
    for face, speed in speeds(states).items():
        servers[face].pace(speed)
    return states


def address_roster(state, face, roster):
    owners = {key: name for name, key in state["keys"].items() if state["players"][name] == face}
    bindings = {}
    for binding in roster["Bindings"]:
        key = binding["PlayerId"]
        check(key in owners and owners[key] not in bindings, f"Unexpected player binding on {face}")
        bindings[owners[key]] = binding["Faction"]
    for member in roster["members"]:
        # Local persistent IDs may coincide even when both players have different keys.
        if member["id"]:
            member["id"] = FACES[face] + "/" + member["id"]
    return dict(players=bindings, members=roster["members"])


def checkpoint(root, state, servers, tool):
    check(servers.keys() == FACES.keys(), "Incomplete planet")
    for server in servers.values():
        server.pace("pause")
    generation = "pair-" + uuid.uuid4().hex
    for server in servers.values():
        check(server.command("save " + generation).startswith("saved ("), "Save failed")
    hashes = {}
    rosters = {}
    for face, path in saves(root, generation).items():
        check((path / "quick.save").is_file(), f"Missing {face} save")
        rosters[face] = address_roster(state, face, json.loads(native(tool, "roster", path)))
        hashes[face] = fingerprint(path)
    updated = dict(state, generation=generation, hashes=hashes, rosters=rosters)
    publish(root / "planet.json", json.dumps(updated, indent=2))
    state.update(updated)


def serve(root, state, port, tool):
    paths = restore(root, state)
    servers = {}
    with ExitStack() as cleanup:
        for index, face in enumerate(FACES):
            servers[face] = Server(root, face, port + index, paths.get(face))
            cleanup.callback(servers[face].close)
        cleanup.callback((root / "status.json").unlink, missing_ok=True)
        deadline = time.monotonic() + 300
        for server in servers.values():
            while True:
                try:
                    server.pace("pause")
                    break
                except ConnectionRefusedError:
                    check(time.monotonic() < deadline, f"Startup timed out: {server.log}")
                    time.sleep(.5)

        if not paths:
            checkpoint(root, state, servers, tool)
        print(f"Planet ready on {LOCAL}:{port} and {port + 1}. Profiles in {root}", flush=True)
        last = time.monotonic()
        while not (root / "stop").exists():
            states = sync(servers)
            publish(root / "status.json", json.dumps(dict(port=port, faces=states, updated=time.time()), indent=2))
            if time.monotonic() - last > 600 or (root / "save").exists():
                checkpoint(root, state, servers, tool)
                (root / "save").unlink(missing_ok=True)
                last = time.monotonic()
            time.sleep(1)
        checkpoint(root, state, servers, tool)


def start(root, terrain, state, args):
    with (root / "server.lock").open("a") as lock, tempfile.TemporaryDirectory() as build:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        check(1024 <= args.port <= 65532, "Invalid base port")
        for port in range(args.port, args.port + 4):
            with socket.socket() as sock:
                sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
                sock.bind((LOCAL, port))
        check(not any(running(profile(root, f)) for f in FACES), "A face is already running")
        players = routes(state.get("players", {}), args.players)
        check(players, "Supply players, for example mars:Ada kenshi:Bo")
        subprocess.run(["bash", MOD / "coordinator/build.sh", build], check=True)
        keys = allowlists(root, players, state.get("keys", {}), Path(build) / "Transfer.dll")
        state.update(terrain=terrain, players=players, keys=keys)
        publish(root / "planet.json", json.dumps(state, indent=2))
        for name in ("stop", "save", "status.json"):
            (root / name).unlink(missing_ok=True)
        signal.signal(signal.SIGINT, lambda *_: (root / "stop").touch())
        signal.signal(signal.SIGTERM, lambda *_: (root / "stop").touch())
        serve(root, state, args.port, Path(build) / "Transfer.dll")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="action", required=True)
    host = commands.add_parser("serve")
    host.add_argument("players", nargs="*")
    host.add_argument("--port", type=int, default=27341)
    join = commands.add_parser("join")
    join.add_argument("player")
    join.add_argument("--headless", action="store_true")
    for verb in ("status", "save", "stop"):
        commands.add_parser(verb)
    args = parser.parse_args()
    terrain = select_map()
    home = Path(os.environ.get("XDG_DATA_HOME", Path.home() / ".local/share"))
    root = Path(os.environ.get("MEITOU_PLANET_SERVER", home / "Meitou-PlanetCircuit-Servers" / terrain)).resolve()
    root.mkdir(mode=0o700, parents=True, exist_ok=True)
    journal = root / "planet.json"
    state = json.loads(journal.read_text()) if journal.exists() else {}
    check(state.get("terrain", terrain) == terrain, "Different Mars terrain")
    if args.action == "serve":
        return start(root, terrain, state, args)
    path = root / "status.json"
    check(path.is_file(), f"Planet offline or starting. Logs in {root}")
    status = json.loads(path.read_text())
    check(time.time() - status["updated"] < 120, "Stale server status")
    if args.action == "join":
        face = state["players"].get(args.player)
        check(face in FACES, "Player is not registered")
        port = status["port"] + list(FACES).index(face)
        client = root / "clients" / args.player
        check((client / "worlds" / FACES[face] / "multiplayer/player.key").exists(), "Missing player key")
        (client / "control").mkdir(exist_ok=True)
        os.environ["MEITOU_CAMPAIGN"] = str(client)
        os.chdir(REPO)
        options = ["--headless", "--fps-limit", "15"] if args.headless else []
        os.execlp("bash", "bash", str(MOD / "face.sh"), face, "--connect", f"tcp://{LOCAL}:{port}",
                  "--no-steam-online", "--player-id", args.player, "--control-dir", str(client / "control"), *options)
    elif args.action == "status":
        print(json.dumps(dict(status, checkpoint=state.get("generation"), saved=state.get("rosters")), indent=2))
    else:
        (root / args.action).touch()


if __name__ == "__main__":
    main()
