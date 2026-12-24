"""PlanetCircuit server routing, clocks and paired recovery."""
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import Mock, patch

from multiplayer import FACES, address_roster, checkpoint, restore, routes, saves, speeds


class PlanetServerTests(unittest.TestCase):
    def test_player_binding_is_stable_across_restarts(self):
        players = routes({}, ["mars:Ada", "kenshi:Bo"])
        self.assertEqual(players, routes(players, ["mars:Ada"]))
        with self.assertRaisesRegex(RuntimeError, "home face"):
            routes(players, ["kenshi:Ada"])
        with self.assertRaisesRegex(RuntimeError, "Expected"):
            routes(players, ["mars:../Bo"])

    def test_clock_slows_only_leading_face_across_midnight(self):
        states = dict(mars=dict(day=3, clock="00:01"), kenshi=dict(day=2, clock="23:59"))
        self.assertEqual(speeds(states), dict(mars="0.75", kenshi="1"))
        states["kenshi"]["clock"] = "23:57"
        self.assertEqual(speeds(states), dict(mars="pause", kenshi="1"))
        states["kenshi"]["clock"] = "00:00"
        states["kenshi"]["day"] = 3
        self.assertEqual(speeds(states), dict(mars="1", kenshi="1"))

    def test_local_id_collision_and_foreign_binding(self):
        state = dict(keys=dict(Ada="A", Bo="B"), players=dict(Ada="mars", Bo="kenshi"))

        def member(face, player):
            roster = dict(Bindings=[dict(PlayerId=player, Faction="clan_1")], members=[dict(id="42")])
            return address_roster(state, face, roster)["members"][0]["id"]

        self.assertNotEqual(member("mars", "A"), member("kenshi", "B"))
        with self.assertRaisesRegex(RuntimeError, "Unexpected"):
            member("mars", "B")

    @patch("multiplayer.native", return_value='{"Bindings":[],"members":[]}')
    def test_half_written_generation_never_replaces_pair(self, native):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            state = dict(keys={}, players={})
            servers = {face: Mock() for face in FACES}

            def save(command):
                generation = command.split()[1]
                for path in saves(root, generation).values():
                    path.mkdir(parents=True, exist_ok=True)
                    (path / "quick.save").write_bytes(b"generation")
                return "saved (test)"

            for server in servers.values():
                server.command.side_effect = save
            checkpoint(root, state, servers, None)
            before = restore(root, state)
            servers["kenshi"].command.side_effect = ConnectionError
            with self.assertRaises(ConnectionError):
                checkpoint(root, state, servers, None)
            disk = json.loads((root / "planet.json").read_text())
            self.assertEqual(restore(root, disk), before)
            (before["mars"] / "quick.save").write_bytes(b"changed")
            with self.assertRaisesRegex(RuntimeError, "Damaged mars"):
                restore(root, disk)
