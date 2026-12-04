"""Offline checks for the native replay fixture's source, destination and click guards."""
from pathlib import Path
import unittest
from unittest.mock import Mock, patch

import replay_checkpoint as fixture
import hunting_replay as hunt


class SkipCheckpointTest(unittest.TestCase):
    def setUp(self):
        self.cp = 1
        self.failed = False
        self.attempt = 0
        self.destination = 2
        self.serial = 1
        self.absent_on = set()
        self.destination_control = True
        self.destination_story = {}
        self.destination_screen = {}
        self.party = dict(role="host", players=2, partyHost=True, partyMembers=[2], partyId=9, myId=1, hostId=1)
        self.requests = []
        self.guest = Mock()
        self.guest.wait_for.return_value = {"id": 2, "host": 1}

    def running(self):
        return None if self.failed and self.attempt in self.absent_on else "hunting1"

    def game(self, method, path, deadline):
        self.requests.append((method, path))
        if path == "/state":
            return dict(mission=dict(running=self.running(), checkpoint=self.cp, checkpointSerial=self.serial),
                        session=self.party, player=dict(control=self.cp != self.destination or self.destination_control, dead=False, down=False),
                        screen=dict({"fadedOut": False, "loading": False}, **(self.destination_screen if self.cp == self.destination else {})))
        if path == "/net":
            return dict(roster=[dict(id=2, downed=True)])
        if path == "/mission/story":
            value = {"failScreen": self.failed, "running": self.running(), "replay": {"name": "hunting1"}}
            if self.cp == self.destination:
                value.update(self.destination_story)
            if self.failed:
                value["failChoices"] = dict(message=self.attempt, skip=self.attempt >= 3, nextCheckpoint=self.destination)
            return value
        if path == "/mission/fail":
            self.failed = True
            self.attempt += 1
        elif path == "/mission/retry-checkpoint":
            self.failed = False
            self.serial += 1
        else:
            self.fail(f"unexpected call {method} {path}")

    def press(self, action, out, cp, verify, deadline):
        self.assertEqual(cp, 1)
        verify()
        self.failed = False
        if action == "Skip":
            self.cp = self.destination
        else:
            self.assertEqual(action, "Retry")
            self.serial += 1

    def run_fixture(self, press, **options):
        rows = []
        with patch.object(fixture, "call", side_effect=self.game), patch.object(fixture, "press_button", side_effect=press):
            fixture.skip_offered_checkpoint(self.guest, "hunting1", 1, 2, Path("."), lambda **fields: rows.append(fields), **options)
        return rows

    def test_two_retries_and_the_offered_destination(self):
        rows = self.run_fixture(self.press)
        self.assertEqual([r["failure"] for r in rows if "offered" in r], [1, 2, 3])
        self.assertEqual(self.requests.count(("POST", "/mission/retry-checkpoint")), 2)
        self.assertEqual(rows[-1]["restoredCheckpoint"], 2)
        self.assertEqual([r["restoredSerial"] for r in rows if "retriedCheckpoint" in r], [2, 3])

    def test_native_thread_ends_while_its_fail_offer_is_still_open(self):
        self.absent_on = {1, 3}
        rows = self.run_fixture(self.press)
        self.assertEqual([r["runningOnOffer"] for r in rows if "offered" in r], [None, "hunting1", None])
        self.assertEqual(self.requests.count(("POST", "/mission/retry-checkpoint")), 1)
        self.assertEqual(rows[-1]["restoredCheckpoint"], 2)

    def test_skip_to_native_stable_menu_can_hand_off_without_locomotion(self):
        self.destination_control = False
        self.destination_story = dict(huntingRabbit=dict(thread=91, stableTask=2))
        rows = self.run_fixture(self.press, destination_ui=hunt.stable_menu_ready)
        self.assertEqual((rows[-1]["restoredCheckpoint"], rows[-1]["restoredVia"]), (2, "destination UI"))

    def test_default_and_inactive_stable_still_require_player_control(self):
        def once(check, seconds, detail, deadline):
            result = check()
            if not result:
                raise RuntimeError(detail)
            return result

        for label in ("default", "thread absent", "still in cutscene", "mission changed", "no stable task", "fail screen"):
            with self.subTest(label=label), patch.object(fixture, "wait", side_effect=once):
                self.setUp()
                self.destination_control = False
                self.destination_story = dict(huntingRabbit=dict(thread=0 if label == "thread absent" else 53,
                                                                  stableTask=0 if label == "no stable task" else 2))
                if label == "still in cutscene":
                    self.destination_screen["cutscene"] = True
                if label == "mission changed":
                    self.destination_story["running"] = "mudtown2"
                if label == "fail screen":
                    self.destination_story["failScreen"] = True
                options = {} if label == "default" else dict(destination_ui=hunt.stable_menu_ready)
                with self.assertRaisesRegex(RuntimeError, "expected hunting1 checkpoint 2"):
                    self.run_fixture(self.press, **options)

    def test_party_replaced_while_reading_skip_button(self):
        def change_party(action, out, cp, verify, deadline):
            self.party["partyId"] = 10
            verify()
        with self.assertRaisesRegex(RuntimeError, "Expected duo host 1, guest 2, party 9"):
            self.run_fixture(change_party)

    def test_another_offer_replaces_the_verified_message_before_click(self):
        def change_message(action, out, cp, verify, deadline):
            self.attempt += 1
            verify()
        with self.assertRaisesRegex(RuntimeError, "Native fail offer changed"):
            self.run_fixture(change_message)

    def test_another_mission_takes_over_fail_screen(self):
        def change_mission(action, out, cp, verify, deadline):
            self.running = lambda: "mudtown3"
            verify()
        with self.assertRaisesRegex(RuntimeError, "observed mission='mudtown3'"):
            self.run_fixture(change_mission)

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
