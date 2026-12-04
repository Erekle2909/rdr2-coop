"""Offline checks for the native replay fixture's source, destination and click guards."""
from pathlib import Path
import unittest
from unittest.mock import Mock, patch

import replay_checkpoint as fixture


class SkipCheckpointTest(unittest.TestCase):
    def setUp(self):
        self.cp = 1
        self.failed = False
        self.attempt = 0
        self.destination = 2
        self.requests = []
        self.guest = Mock()
        self.guest.wait_for.return_value = {"id": 2}

    def game(self, method, path, deadline):
        self.requests.append((method, path))
        if path == "/state":
            return dict(mission=dict(running="hunting1", checkpoint=self.cp),
                        session=dict(role="host", players=2), player=dict(control=True, dead=False, down=False),
                        screen=dict(fadedOut=False, loading=False))
        if path == "/net":
            return dict(roster=[dict(id=2, downed=True)])
        if path == "/mission/story":
            value = {"failScreen": self.failed}
            if self.failed:
                value["failChoices"] = dict(message=self.attempt, skip=self.attempt >= 3, nextCheckpoint=self.destination)
            return value
        if path == "/mission/fail":
            self.failed = True
            self.attempt += 1
        elif path == "/mission/retry-checkpoint":
            self.failed = False
        else:
            self.fail(f"unexpected call {method} {path}")

    def press(self, mission, out, cp, choices, deadline):
        self.assertEqual((mission, cp, choices["nextCheckpoint"]), ("hunting1", 1, 2))
        self.failed, self.cp = False, 2

    def run_fixture(self, press):
        rows = []
        with patch.object(fixture, "call", side_effect=self.game), patch.object(fixture, "press_skip", side_effect=press):
            fixture.skip_offered_checkpoint(self.guest, "hunting1", 1, 2, Path("."), lambda **fields: rows.append(fields))
        return rows

    def test_two_retries_and_the_offered_destination(self):
        rows = self.run_fixture(self.press)
        self.assertEqual([r["failure"] for r in rows if "offered" in r], [1, 2, 3])
        self.assertEqual(self.requests.count(("POST", "/mission/retry-checkpoint")), 2)
        self.assertEqual(rows[-1]["restoredCheckpoint"], 2)

    def test_unexpected_skip_would_pass_the_test_objective(self):
        self.destination = 4
        with self.assertRaisesRegex(RuntimeError, "differs from the requested checkpoint"):
            self.run_fixture(lambda *args: self.fail("unexpected click"))
        self.assertEqual(self.guest.send.call_args.args[0], {"cmd": "up"})
        self.assertEqual(self.cp, 1)

    def test_natural_progress_prevents_failure_at_new_checkpoint(self):
        def advance(command):
            if command["cmd"] == "down":
                self.cp = 2
        self.guest.send.side_effect = advance
        with self.assertRaisesRegex(RuntimeError, "source checkpoint"):
            self.run_fixture(lambda *args: self.fail("unexpected click"))
        self.assertNotIn(("POST", "/mission/fail"), self.requests)

    def test_only_adjacent_button_words_match(self):
        first = dict(text="Skip", x=120, y=20, width=22, height=13)
        second = dict(text="Checkpoint", x=148, y=21, width=71, height=12)
        self.assertEqual(fixture.button_words([first, second]), (first, second))
        self.assertIsNone(fixture.button_words([first, {**second, "y": 55}]))
        self.assertIsNone(fixture.button_words([first, {**second, "x": 255}]))

if __name__ == "__main__":
    unittest.main()
