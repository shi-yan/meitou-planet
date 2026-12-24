"""Coordinator invariants independent of the game installation."""
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

from campaign import Campaign, fingerprint, verify


class CampaignTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.campaign = Campaign(self.root, "terrain", None, True)
        self.data = dict(Day=2, Hour=3, Minute=4, party=[dict(id="17", items=["hat"])], money=444)
        self.folder = self.campaign.profile("mars") / "save" / "local"
        self.folder.mkdir(parents=True)
        self.file = self.folder / "quick.save"
        self.file.write_bytes(b"local state")
        save = dict(name="local", hash=fingerprint(self.folder), data=self.data)
        self.campaign.commit(owner="mars", saves={"mars": save})

    def test_duplicate_and_old_request_do_not_launch(self):
        with patch.object(self.campaign, "launch") as launch:
            with self.assertRaisesRegex(RuntimeError, "duplicate"):
                self.campaign.run("travel", "mars")
            with self.assertRaisesRegex(RuntimeError, "Stale revision"):
                self.campaign.run("travel", "kenshi", 0)
            launch.assert_not_called()

    def test_replaced_save_and_changed_map_rejected(self):
        self.file.write_bytes(b"older state")
        with self.assertRaisesRegex(RuntimeError, "Checkpoint changed"):
            self.campaign.run("resume")
        with self.assertRaisesRegex(RuntimeError, "different Mars map"):
            Campaign(self.root, "other", None, True)

    def test_failed_arrival_preserves_parked_owner(self):
        with patch.object(self.campaign, "launch", side_effect=OSError):
            with self.assertRaises(OSError):
                self.campaign.run("travel", "kenshi")
        restored = Campaign(self.root, "terrain", None, True)
        self.assertEqual(restored.state["owner"], "mars")
        self.assertEqual(restored.saved("mars"), self.folder)

    def test_stale_clock_duplicate_id_and_incomplete_receipts(self):
        for change in (dict(Minute=3), dict(party=self.data["party"] * 2),
                       dict(party=[dict(id="17", items=[])]), dict(money=0)):
            with self.subTest(change=change), self.assertRaises(RuntimeError):
                verify(self.data, dict(self.data, **change), arrival=True)
        verify(self.data, dict(self.data, Day=3, Hour=0), arrival=True)
