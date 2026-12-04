import contextlib
import io
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import Mock, patch

import guest_stow_check as stow
import hunting_replay as hunt
import replay_checkpoint


class HuntingReplayRoute(unittest.TestCase):
    def test_each_cli_mode_uses_only_its_offered_ride_edges(self):
        for flag, edges in [(None, []), ("--skip-valentine-ride", [(1, 2)]), ("--skip-rides", [(1, 2), (3, 4)])]:
            with self.subTest(flag=flag), TemporaryDirectory() as output:
                args = stow.parse_args(["--replay"] + ([flag] if flag else []))
                guest = Mock()
                cp = -1
                moves = []
                def game(method, path, params=None):
                    nonlocal cp
                    if path == "/state":
                        cp += 1
                        return dict(player=dict(control=True, pos=[0, 0, 0], mount=0 if cp == 4 else 10),
                                    screen=dict(cutscene=False, cutsceneName=None, fadingOut=False, fadedOut=False, loading=False),
                                    mission=dict(checkpoint=cp, objectives=[]))
                    if path == "/mission/story":
                        return dict(running="hunting1", failScreen=False, huntingRabbit=dict(task=1 if cp in (1, 3, 4) else None,
                                    hosea=[50, 0, 0], stage=1, rabbits=[dict(worldId=55, dead=False)]))
                    if path == "/act/move":
                        moves.append((cp, params["x"]))
                    else:
                        self.fail(path)
                with (patch.object(hunt, "call", game), patch.object(hunt.time, "sleep"),
                      patch.object(replay_checkpoint, "skip_offered_checkpoint") as skip):
                    hunt.drive_to_rabbits(Path(output), 20, skip_with=guest, skip_checkpoints=args.skip_checkpoints)
                self.assertEqual([(row.args[2], row.args[3]) for row in skip.call_args_list], edges)
                self.assertTrue(all(row.args[:2] == (guest, "hunting1") for row in skip.call_args_list))
                self.assertEqual(moves, [(source, 50) for source in (1, 3) if (source, source + 1) not in edges])
                guest.quit.assert_not_called()

    def test_skip_options_are_exclusive_and_require_replay(self):
        for argv in (["--skip-rides"], ["--skip-valentine-ride"], ["--replay", "--skip-rides", "--skip-valentine-ride"]):
            with self.subTest(argv=argv), contextlib.redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
                stow.parse_args(argv)


class RabbitPickup(unittest.TestCase):
    def setUp(self):
        self.rabbit = dict(slot=1, handle=31, worldId=44, position=[4, 5, 6], dead=True, stowed=False)
        self.state = dict(stage=3, thread=23, horseHandle=55, horse=[14, 5, 6], rabbits=[self.rabbit])
        self.identity = dict(thread=23, horseHandle=55, slot=1, handle=31, worldId=44)

    def test_requires_original_native_rabbit_horse_thread_and_current_world_id(self):
        self.assertEqual(stow.exact_rabbit(self.state, self.identity, 3), self.rabbit)
        for key, value in [("handle", 32), ("worldId", 45), ("worldId", 0), ("slot", 2), ("dead", False), ("stowed", True)]:
            with self.subTest(key=key):
                self.assertFalse(stow.exact_rabbit(dict(self.state, rabbits=[dict(self.rabbit, **{key: value})]), self.identity, 3))
        for key in ("thread", "horseHandle", "stage"):
            self.assertFalse(stow.exact_rabbit(dict(self.state, **{key: 999}), self.identity, 3))

    def test_native_cargo_can_leave_world_replication_after_attachment(self):
        final = dict(self.rabbit, stowed=True, worldId=0)
        self.assertEqual(stow.exact_rabbit(dict(self.state, stage=5, rabbits=[final]), self.identity, 5), final)
        self.assertFalse(stow.exact_rabbit(dict(self.state, stage=5, rabbits=[dict(final, handle=32)]), self.identity, 5))
        self.assertFalse(stow.exact_rabbit(dict(self.state, stage=5, rabbits=[dict(final, worldId=45)]), self.identity, 5))

    def test_host_must_observe_fresh_state_for_this_guest_and_load(self):
        remote = dict(id=2, pos=[4, 5, 6], hasState=True, stateSeq=7, heardAgeMs=38,
                      carrying=0xDFB55C81, carryKind=1, downed=False)
        def read(row, host=1):
            return stow.guest_state(dict(myId=host, hostId=host, roster=[row]), 1, 2, True)
        self.assertEqual(read(remote), remote)
        for key, value in [("id", 3), ("stateSeq", 0), ("heardAgeMs", 2000), ("carrying", 0), ("carryKind", 2), ("downed", True)]:
            with self.subTest(key=key):
                self.assertFalse(read(dict(remote, **{key: value})))
        self.assertFalse(read(remote, host=3))

    def test_only_current_host_can_confirm_this_exact_shot_on_this_rabbit(self):
        receipt = {"from": 1, "kind": "ConfirmedKill", "text": "29 44"}
        self.assertTrue(stow.confirmed_shot(receipt, 1, 29, 44))
        for change in ({"from": 2}, {"kind": "Text"}, {"text": "28 44"}, {"text": "29 45"}, {"text": "29 44 1"}):
            self.assertFalse(stow.confirmed_shot(dict(receipt, **change), 1, 29, 44))
        self.assertFalse(stow.confirmed_shot(dict(receipt, text="0 44"), 1, 0, 44))

    def test_held_bow_rejects_changed_shot_counter_and_replaced_rabbit(self):
        before = dict(shots=7, stateSeq=1)
        aimed = dict(before, weapon=0x88A8505C, aiming=True, aimAt=[4,5,6], stateSeq=2, stateTimeMs=1200)
        rabbit = dict(self.rabbit, dead=False)
        live = dict(self.state, stage=2, rabbits=[rabbit])
        for description, rows, states in [
                ("fired during aim", [before, dict(aimed, shots=8)], [live, live]),
                ("rabbit changed", [before, aimed], [live, dict(live, rabbits=[dict(rabbit, handle=32)])])]:
            with self.subTest(description=description), patch.object(stow, "rabbit_state", side_effect=states), \
                    patch.object(stow, "bow_peer", side_effect=rows), patch.object(stow.time, "sleep"):
                with self.assertRaisesRegex(RuntimeError, description):
                    stow.hold_bow(Mock(), self.identity, 1, 2)

    def test_only_one_transmitted_release_of_the_held_bow_passes(self):
        held = dict(shots=255, stateSeq=10, weapon=0x88A8505C)
        self.assertFalse(stow.bow_released(held, held))
        self.assertTrue(stow.bow_released(dict(held, stateSeq=11, shots=0), held))
        for peer in [dict(held, stateSeq=11, shots=1), dict(held, stateSeq=11, shots=0, weapon=99)]:
            with self.assertRaises(RuntimeError):
                stow.bow_released(peer, held)

    def test_stow_route_requires_a_real_destination(self):
        standin = dict(horseIsStandIn=True, horseWorldId=66, horseModel=71, horse=[4, 5, 6])
        mounted = dict(hostMountModel=71, hostMountPos=[4, 5, 5.5], hostMountAgeMs=1200)
        self.assertEqual(stow.stow_route(standin, mounted), ("stand-in horse", {}))
        self.assertEqual(stow.stow_route(standin, {}), ("mirrored world horse", dict(horse=66, horseModel=71)))
        self.assertEqual(stow.stow_route(dict(standin, horseIsStandIn=False), mounted),
                         ("mirrored world horse", dict(horse=66, horseModel=71)))
        with self.assertRaisesRegex(RuntimeError, "no represented mission horse"):
            stow.stow_route(dict(standin, horseIsStandIn=False, horseWorldId=0), mounted)

    def test_walk_to_horse_requires_in_transit_and_arrival_observations(self):
        bot = Mock()
        rows = [dict(id=2, pos=[x, 5, 6], hasState=True, stateSeq=i, heardAgeMs=2, carrying=0xDFB55C81,
                     carryKind=1, downed=False) for i, x in enumerate((4, 8, 13.5), 1)]
        nets = [dict(myId=1, hostId=1, roster=[r]) for r in rows]
        with patch.object(stow, "rabbit_state", return_value=self.state), patch.object(stow, "call", side_effect=nets), patch.object(stow.time, "sleep"):
            result = stow.walk_to_cargo(bot, self.identity, 1, 2, pickup=rows[0])
        self.assertEqual(bot.send.call_args.args[0]["speed"], 2)
        self.assertEqual(result["inTransit"]["stateSeq"], 2)
        self.assertEqual(result["guest"]["stateSeq"], 3)

    def test_shot_pickup_walk_and_stow_use_same_owner_and_entity(self):
        bot = Mock(events=[])
        phase, stage = "live", 1
        weapon, shots, aim = 0, 0, None
        seq = 0
        walking = iter((8, 13.5))

        def command(cmd):
            nonlocal phase, stage, weapon, shots, aim
            name = cmd["cmd"]
            if name == "weapon":
                weapon = 0x88A8505C if cmd["name"] == "weapon_bow" else 0
            elif name == "aim":
                aim = None if cmd.get("off") else [cmd["x"], cmd["y"], cmd["z"]]
            elif name == "shoot":
                self.assertEqual((weapon, aim), (0x88A8505C, [4,5,6]))
                shots += 1
                self.assertEqual(cmd["target"], "44")
                phase, stage = "shot", 3
            elif name == "move":
                if phase == "shot":
                    self.assertEqual(cmd["x"], 4)
                    phase = "atRabbit"
                else:
                    self.assertEqual((phase, cmd["x"], cmd["speed"]), ("holding", 14, 2))
                    phase = "walking"
            elif name in ("pickup", "stow"):
                self.assertEqual((cmd["owner"], cmd["target"]), (1, 44))
                if name == "pickup":
                    self.assertEqual(phase, "atRabbit")
                    phase = "holding"
                else:
                    self.assertEqual(phase, "atHorse")
                    phase, stage = "stowed", 5

        def event(name, timeout, pred=None, since=0):
            entry = {"joined": dict(host=1, id=2), "world": dict(npcs=[dict(model="0xDFB55C81", id=44, dist=8)]),
                     "shot": dict(entity=44, owner=1, sequence=29, weapon=weapon), "notice": {"from": 1, "kind": "ConfirmedKill", "text": "29 44"},
                     "pickup": dict(entity=44, owner=1, dist=0.5),
                     "stow": dict(entity=44, owner=1, horse=67)}[name]
            self.assertTrue(pred is None or pred(entry))
            return entry

        def mission():
            rabbit = dict(self.rabbit, dead=stage != 1, stowed=stage == 5, worldId=0 if stage == 5 else 44)
            return dict(self.state, stage=stage, rabbits=[rabbit], horseIsStandIn=False, horseWorldId=67, horseModel=80)

        def net(method, path):
            nonlocal seq, phase
            self.assertEqual((method, path), ("GET", "/net"))
            seq += 1
            x = next(walking) if phase == "walking" else 4
            if x == 13.5:
                phase = "atHorse"
            carrying = phase in ("holding", "walking", "atHorse")
            peer = dict(id=2, pos=[x, 5, 6], hasState=True, stateSeq=seq, stateTimeMs=seq*400, heardAgeMs=0,
                        weapon=weapon, shots=shots, aiming=aim is not None, aimAt=aim,
                        carrying=0xDFB55C81 if carrying else 0, carryKind=int(carrying), downed=False)
            return dict(myId=1, hostId=1, roster=[peer])

        bot.send.side_effect = command
        bot.wait_for.side_effect = event
        evidence = {}
        with patch.object(stow, "rabbit_state", mission), patch.object(stow, "call", net), patch.object(stow.time, "sleep"):
            stow.run(bot, 1, evidence)
        self.assertEqual(evidence["afterStow"]["stage"], 5)
        self.assertEqual(evidence["confirmedKill"]["text"], "29 44")
        self.assertEqual(evidence["bowHold"]["last"]["shots"], 0)
        self.assertGreaterEqual(evidence["bowHold"]["elapsedMs"], 5000)
        self.assertEqual(evidence["bowRelease"]["shots"], 1)
        self.assertEqual(evidence["stowRoute"], "mirrored world horse")
        self.assertEqual(evidence["carryToHorse"]["inTransit"]["pos"], [8, 5, 6])


if __name__ == "__main__":
    unittest.main()
