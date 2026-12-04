import unittest
from pathlib import Path
from tempfile import TemporaryDirectory
from unittest.mock import Mock, patch

import winter4_freight_check as check


class FreightGuardEvidence(unittest.TestCase):
    def setUp(self):
        self.first = dict(slot=19, actor=300, worldId=10, model=20, dead=True)
        self.last = dict(slot=24, actor=301, worldId=11, model=20, dead=False)
        self.before = dict(thread=4, cleared=False, guards=[self.first, self.last])
        self.after = dict(self.before, cleared=True, guards=[self.first, dict(self.last, dead=True)])

    def drive(self, after, receipts):
        bot = Mock(id=3, host=1)
        shots = []
        def ask(cmd, **args):
            if cmd == "shoot":
                self.assertEqual(args, dict(owner=1, ped=11, damage=40))
                shots.append(args)
            if cmd == "ped":
                return dict(ok=True, position=[0, 0, 0], dead=bool(shots), confirmedKills=receipts if shots else 0)
            return dict(ok=True, position=[1, 1, 1])
        bot.ask.side_effect = ask
        with (patch.object(check.bridge, "call", return_value=dict(myId=1, hostId=1)),
              patch.object(check, "read_guards", side_effect=lambda: after if shots else self.before),
              patch.object(check.time, "monotonic", side_effect=range(100)), patch.object(check.time, "sleep")):
            evidence = {}
            check.run(bot, 20, evidence)
            self.assertEqual(len(evidence["shots"]), 1)

    def test_guest_receipt_and_native_transition(self):
        self.drive(self.after, 1)

    def test_requires_guest_credit_and_native_progress(self):
        for after, receipts in [(self.after, 0), (dict(self.after, cleared=False), 1),
                                (dict(self.after, thread=5), 1), (dict(self.after, guards=[self.first]), 1)]:
            with self.subTest(after=after, receipts=receipts), self.assertRaises(RuntimeError):
                self.drive(after, receipts)

    def test_requires_both_authored_handles_and_pending_gate(self):
        for state in [dict(self.before, cleared=True), dict(self.before, guards=[self.last]),
                      dict(self.before, guards=[dict(self.first, dead=False), self.last]),
                      dict(self.before, guards=[self.first, dict(self.last, dead=True)]),
                      dict(self.before, guards=[self.first, dict(self.last, worldId=0)])]:
            self.assertIsNone(check.last_guard(state))
        for field in ("slot", "actor", "worldId", "model"):
            replaced = dict(self.last, **{field: 99})
            self.assertIsNone(check.native_target(self.before, dict(self.after, guards=[self.first, replaced])))

    def test_stages_offered_native_checkpoints_and_stops_before_the_freight_kill(self):
        current = 0
        screen = {k: False for k in ("cutscene", "fadingOut", "fadedOut", "loading")}
        def read(method, path):
            if path == "/state":
                return dict(mission=dict(running="winter4", checkpoint=current), screen=screen,
                            player=dict(control=True, dead=False, down=False))
            return dict(running="winter4", failScreen=False)
        def skip(bot, name, source, dest, out, record, deadline):
            nonlocal current
            self.assertEqual((name, source, dest), ("winter4", current, current + 1))
            self.assertLessEqual(dest, 7)
            current = dest
        with (patch.object(check, "call", side_effect=read), patch.object(check, "skip_offered_checkpoint", side_effect=skip) as offered,
              patch.object(check.time, "monotonic", return_value=0)):
            record = Mock()
            check.stage_replay(Mock(), Path("."), 30, record)
            self.assertEqual(offered.call_count, 7)
            record.assert_called_once_with(stagedCheckpoint=7)
            current = 8
            with self.assertRaisesRegex(RuntimeError, "beyond the freight gunfight"):
                check.stage_replay(Mock(), Path("."), 30, record)

    def test_can_reach_one_guard_via_an_ordinary_scoped_first_shot(self):
        bot = Mock(id=3, host=1)
        shots = []
        def ask(cmd, **args):
            if cmd == "shoot":
                self.assertEqual((args["owner"], args["damage"]), (1, 40))
                shots.append(args["ped"])
            if cmd == "ped":
                dead = args["ped"] in shots
                return dict(ok=True, dead=dead, position=[2, 0, 0], confirmedKills=int(dead))
            return dict(ok=True, position=[0, 0, 0])
        def native():
            guards = [dict(g, dead=g["worldId"] in shots) for g in (self.first, self.last)]
            return dict(thread=4, cleared=len(shots) == 2, guards=guards)
        bot.ask.side_effect = ask
        with (patch.object(check.bridge, "call", return_value=dict(myId=1, hostId=1)),
              patch.object(check, "read_guards", side_effect=native), patch.object(check.time, "sleep")):
            evidence = {}
            check.run(bot, 4, evidence)
        self.assertEqual(shots, [10, 11])
        self.assertEqual(evidence["setupShots"], [dict(slot=19, owner=1, ped=10)])
        self.assertTrue(evidence["before"]["guards"][0]["dead"])
        self.assertFalse(evidence["before"]["cleared"])
        self.assertEqual(evidence["guestAfter"]["confirmedKills"], 1)

    def test_earlier_guard_setup_is_not_the_measured_encounter(self):
        with patch.object(check, "call", side_effect=[dict(mission=dict(running="winter4", checkpoint=6)),
                         dict(running="winter4", failScreen=False, freightGuards=self.before)]):
            self.assertEqual(check.read_guards(), {})

    def test_approach_is_incremental_and_refuses_distant_worlds(self):
        bot = Mock(host=1)
        bot.ask.return_value = {"ok": True}
        view = {"position": [100, 0, 0]}
        self.assertFalse(check.approach(bot, view, {"position": [0, 0, 0]}, 100, 2))
        bot.ask.assert_called_once_with("move", owner=1, x=7., y=0., z=0.)
        self.assertFalse(check.approach(bot, view, {"position": [-200, 0, 0]}, 100, 2))
        self.assertEqual(bot.ask.call_count, 1)

    def test_default_entry_launches_and_cleans_only_its_replay(self):
        with (TemporaryDirectory() as tmp, patch.object(check.bridge, "REPO", tmp), patch("sys.argv", ["winter4_freight_check"]),
              patch.object(check, "prepare", return_value=(19, 1)), patch.object(check, "server_args", return_value=(None, 1, "")),
              patch.object(check, "FreightGuest", return_value=Mock(id=2, host=1)),
              patch.object(check, "call", side_effect=[dict(myId=1, hostId=1), {}, dict(running="winter4", replay=dict(name="winter4"))]) as calls,
              patch.object(check, "stage_replay") as stage, patch.object(check, "run", side_effect=RuntimeError("no guest receipt")),
              patch.object(check, "stop_replay") as stop, patch("builtins.print")):
            self.assertEqual(check.main(), 1)
            self.assertIn(unittest.mock.call("POST", "/mission/replay", {"name": "winter4"}), calls.call_args_list)
            stage.assert_called_once()
            stop.assert_called_once_with(19, "winter4")

    def test_checkpoint_guest_maps_only_observed_join_and_its_own_down_or_revive(self):
        guest = object.__new__(check.FreightGuest)
        guest.id, guest.host, guest.ask = 3, 1, Mock(return_value={"ok": True})
        self.assertEqual(guest.wait_for("joined", 1), {"id": 3, "host": 1})
        guest.send({"cmd": "down"})
        guest.send({"cmd": "up"})
        self.assertEqual(guest.ask.call_args_list, [unittest.mock.call("down"), unittest.mock.call("revive", player=3)])
        with self.assertRaises(ValueError):
            guest.send({"cmd": "shoot"})


if __name__ == "__main__":
    unittest.main()
