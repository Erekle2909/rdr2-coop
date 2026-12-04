import contextlib
import io
import math
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import Mock, patch

import guest_stow_check as stow
import hunting_replay as hunt
import replay_checkpoint


class HuntingReplayRoute(unittest.TestCase):
    def drive_frames(self, frames):
        # One host state and its corresponding mission observation per tick.
        handoff = (4, hunt.CAMP, 0, dict(stage=1, rabbits=[dict(worldId=11, dead=False)]))
        frames = iter([*frames, handoff])
        actions = []
        native = {}
        def game(method, path, params=None):
            nonlocal native
            if path == "/state":
                cp, pos, mount, native = next(frames)
                return dict(player=dict(pos=pos, mount=mount, control=True),
                            mission=dict(checkpoint=cp, objectives=[hunt.RABBITS]),
                            screen=dict(cutscene=False, cutsceneName=None, loading=False, fadedOut=False, fadingOut=False))
            if path == "/mission/story":
                return dict(running="hunting1", failScreen=False, huntingRabbit=dict(task=0, **native))
            actions.append((path, params))
        with (TemporaryDirectory() as output, patch.object(hunt, "call", game), patch.object(hunt.time, "sleep")):
            hunt.drive_to_rabbits(Path(output), 30)
        return actions

    def test_stable_uses_both_native_entities_and_recovers_premature_dismount(self):
        inside = (-362.701, 786.366, 116.185)  # on foot before RCHNT1_MCS1A in the completed run
        outside = (-355.209, 787.448, 116.696)
        def frame(pos, mount, horse, player_in, horse_in):
            return (1, pos, mount, dict(horse=horse, horseHandle=71, playerInsideStable=player_in, horseInsideStable=horse_in))
        actions = self.drive_frames([
            frame(inside, 0, outside, True, False), frame(outside, 0, outside, False, False),
            frame(inside, 71, inside, True, False), frame(inside, 71, inside, True, True),
            frame(inside, 0, inside, True, True),
        ])
        self.assertEqual(actions[0][1]["x"], outside[0])
        self.assertEqual(actions[1], ("/act/interact", dict(action="mount", target=71)))
        self.assertEqual(actions[2][1]["x"], hunt.VALENTINE[-1][0])
        self.assertEqual(actions[3:], [("/act/interact", dict(action="dismount"))])
        self.assertEqual(self.drive_frames([frame(outside, 0, inside, False, True)])[0][0], "/act/move")
        self.assertEqual(self.drive_frames([frame(inside, 92, inside, True, True)])[0][1], dict(action="dismount"))
        with self.assertRaisesRegex(RuntimeError, "HorseShop volume"):
            self.drive_frames([(1, inside, 71, dict(horse=inside, horseHandle=71))])

    def test_late_ride_keeps_the_hairpin_with_hosea_across_the_slope(self):
        trail = hunt.CLEARING[hunt.SWITCHBACK_START:]
        far_side = (1818.327, 1282.753, 197.774)
        frames = [(3, point, 71, dict(hosea=far_side)) for point in trail[:-1]]
        points = [(p["x"], p["y"], p["z"]) for path, p in self.drive_frames(frames) if path == "/act/move"]
        self.assertEqual(points, trail[1:])
        self.assertGreater(max(point[1] for point in points), 1305)

    def test_valentine_exit_uses_the_uphill_track_once_per_leg(self):
        horse = 125707
        road = hunt.VALENTINE_EXIT
        frames = []
        for index, pos in enumerate(road[:-1]):
            hosea = road[min(len(road) - 1, index + 2)]
            frames.extend([(3, pos, horse, dict(horseHandle=horse, hosea=hosea))] * 2)
        actions = self.drive_frames(frames)
        self.assertEqual([p for path, p in actions if path == "/act/hunting-ride-leg"],
                         [dict(x=x, y=y, z=z, horse=horse) for x, y, z in road[1:]])
        self.assertEqual(len(actions), len(road) - 1)
        self.assertLess(max(math.dist(a, b) for a, b in zip(road, road[1:])), 16)

    def test_valentine_exit_rejects_the_recorded_eastbound_divergence(self):
        horse = 125707
        waiting = dict(horseHandle=horse, hosea=(-315.47, 863.0, 118.32))
        # At the lower fork the previous driver travelled east while the same
        # any-means target was reissued about every 6.6s until the mission failed.
        positions = [(-338.690, 822.871, 117.446), (-326.593, 827.398, 118.595), (-314.192, 827.624, 119.692)]
        first = self.drive_frames([(3, pos, horse, waiting) for pos in positions[:2]])
        self.assertEqual(first, [("/act/hunting-ride-leg", dict(x=-339.4, y=828.0, z=117.6, horse=horse))])
        with self.assertRaisesRegex(RuntimeError, "Left the recorded Valentine turn"):
            self.drive_frames([(3, pos, horse, waiting) for pos in positions])
        with self.assertRaisesRegex(RuntimeError, "tracked horse"):
            self.drive_frames([(3, positions[0], horse + 1, waiting)])
        self.assertEqual(self.drive_frames([(3, hunt.VALENTINE_EXIT[6], horse,
                                             dict(horseHandle=horse, hosea=hunt.VALENTINE_EXIT[3]))]), [])

    def test_camp_waits_for_the_native_rabbit_area_then_dismounts(self):
        # The retained CP4 trace reached camp at 562s, still mounted. Its area
        # blip appeared at 586.8s and the rider dismounted at 588.9s.
        frames = [(4, (1803.747, 1270.002, 193.704), 71, {}),
                  (4, hunt.CAMP, 71, {}), (4, hunt.CAMP, 71, dict(areaMarker=(1715, 1264, 174)))]
        before = self.drive_frames(frames)
        self.assertEqual(len(before), 1)
        self.assertEqual(before[0][0], "/act/move")
        self.assertEqual(before[0][1]["x"], hunt.CAMP_APPROACH[0][0])
        self.assertEqual(self.drive_frames(frames + [(4, hunt.CAMP, 71, dict(areaMarker=hunt.RABBITS))]),
                         before + [("/act/interact", dict(action="dismount"))])

    def test_saddle_approach_uses_the_shires_live_left_flank(self):
        # Task 4 from the two retained hunting1 replays.
        horse = (-113.711, -16.291, 96.069)
        success = (-114.655, -16.899, 95.930)
        stalled = (-112.606, -16.150, 95.882)
        self.assertIsNone(hunt.shire_saddle_approach(success, horse, 44.95619))
        around = hunt.shire_saddle_approach(stalled, horse, 44.95619)
        across = hunt.shire_saddle_approach(around, horse, 44.95619)
        contact = hunt.shire_saddle_approach(across, horse, 44.95619)
        self.assertLess(math.dist(contact, success), .24)
        self.assertGreater(math.dist(around, horse), 2)
        self.assertGreater(math.dist(across, horse), 2)
        self.assertIsNone(hunt.shire_saddle_approach(contact, horse, 44.95619))
        self.assertEqual(hunt.shire_saddle_approach(stalled, horse, None), around)
        with self.assertRaisesRegex(RuntimeError, "heading"):
            hunt.shire_saddle_approach(stalled, (0, 0, 0), None)
        self.assertIsNone(hunt.shire_saddle_approach((.2, 1.02, 0), (0, 0, 0), 270))
        self.assertIsNotNone(hunt.shire_saddle_approach((-.2, -1.02, 0), (0, 0, 0), 270))

    def test_shire_transfer_waits_for_task_four_on_the_left(self):
        left = (-114.655, -16.899, 95.930)
        frames = iter([(0, 4, (-112.606, -16.150, 95.882)), (0, 3, left), (0, 4, left), (4, 0, left)])
        posts = []
        cp = task = None
        def game(method, path, params=None):
            nonlocal cp, task
            if path == "/state":
                cp, task, pos = next(frames)
                return dict(player=dict(pos=pos, mount=0, control=True), mission=dict(checkpoint=cp, objectives=[]),
                            screen=dict(cutscene=False, cutsceneName=None, loading=False, fadedOut=False, fadingOut=False))
            if path == "/mission/story":
                return dict(running="hunting1", failScreen=False, huntingRabbit=dict(
                    task=task, horse=(-113.711, -16.291, 96.069), horseHeading=44.95619, horseHandle=187,
                    stage=1, rabbits=[dict(worldId=12, dead=False)]))
            posts.append((task, path, params))
        with (TemporaryDirectory() as output, patch.object(hunt, "call", game), patch.object(hunt.time, "sleep")):
            hunt.drive_to_rabbits(Path(output), 20)
        self.assertEqual([(task, path) for task, path, _ in posts],
                         [(4, "/act/move"), (4, "/act/interact"), (4, "/act/prompt"), (4, "/act/prompt")])
        self.assertEqual(posts[1][2], dict(action="face", target=187))
        self.assertEqual(posts[-1][2]["control"], "INPUT_SADDLE_TRANSFER")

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

    def test_one_raw_score_for_the_exact_rabbit_independent_of_fatal_visual_receipts(self):
        line = f"kill animal {stow.RABBIT_MODEL}"
        score = dict(ev="notice", kind="Score", text=line + "\nshot 29 44", **{"from": 1})
        read = lambda events: [s["matched"] for s in stow.rabbit_scores(events, 1, 29, 44)]
        self.assertEqual(read([dict(score, kind="ConfirmedKill"), dict(score, **{"from": 3}), score]), [True])
        self.assertEqual(read([score, score]), [True, True])
        self.assertEqual(read([dict(score, text=line + "\nshot 29 45"), dict(score, text=line)]), [False, False])
        self.assertEqual(read([dict(score, text="kill animal 13\nshot 29 44")]), [])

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

    def run_stow_fixture(self, tracking, emit_score, require_score=False, reserved=True):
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
                if emit_score:
                    bot.events.append({"ev": "notice", "from": 1, "kind": "Score", "text": f"kill animal {stow.RABBIT_MODEL}\nshot 29 44"})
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
            if name == "custody":
                entry = dict(entity=44, owner=1, carrier=2 if reserved else 3)
                return entry if pred(entry) else None
            entry = {"joined": dict(host=1, id=2), "world": dict(npcs=[dict(model="0xDFB55C81", id=44, dist=8)]),
                     "shot": dict(entity=44, owner=1, sequence=29, weapon=weapon), "notice": {"from": 1, "kind": "ConfirmedKill", "text": "29 44"},
                     "pickup": dict(entity=44, owner=1, dist=0.5),
                     "stow": dict(entity=44, owner=1, horse=67)}[name]
            self.assertTrue(pred is None or pred(entry))
            return entry

        def mission():
            rabbit = dict(self.rabbit, dead=stage != 1, stowed=stage == 5, worldId=0 if stage == 5 else 44)
            return dict(self.state, stage=stage, rabbits=[rabbit], horseIsStandIn=False, horseWorldId=67, horseModel=80,
                        scoreTracking=tracking)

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
            try:
                stow.run(bot, 1, evidence, require_score=require_score)
            except RuntimeError as err:
                evidence["error"] = str(err)
        return evidence

    def test_shot_pickup_walk_and_stow_use_same_owner_and_entity(self):
        evidence = self.run_stow_fixture(dict(scoreboard=True, huntingContest=False), True)
        self.assertNotIn("error", evidence)
        self.assertEqual(evidence["guestStow"]["status"], "verified")
        self.assertEqual(evidence["pickupReservation"], dict(entity=44, owner=1, carrier=2))
        self.assertEqual(evidence["animalScore"]["status"], "verified")
        self.assertEqual(evidence["afterStow"]["stage"], 5)
        self.assertEqual(evidence["confirmedKill"]["text"], "29 44")
        self.assertEqual([credit["matched"] for credit in evidence["rabbitScores"]], [True])
        self.assertEqual(evidence["bowHold"]["last"]["shots"], 0)
        self.assertGreaterEqual(evidence["bowHold"]["elapsedMs"], 5000)
        self.assertEqual(evidence["bowRelease"]["shots"], 1)
        self.assertEqual(evidence["stowRoute"], "mirrored world horse")
        self.assertEqual(evidence["carryToHorse"]["inTransit"]["pos"], [8, 5, 6])

    def test_guest_cannot_walk_off_or_stow_without_its_host_reservation(self):
        evidence = self.run_stow_fixture(dict(scoreboard=True, huntingContest=False), True, reserved=False)
        self.assertIn("reserve", evidence["error"])
        self.assertNotIn("carryToHorse", evidence)

    def test_verified_cargo_survives_missing_disabled_or_required_scoring(self):
        for tracking, required, status, error in [
                (dict(scoreboard=False, huntingContest=False), False, "disabled", False),
                (dict(scoreboard=False, huntingContest=False), True, "disabled", True),
                (dict(scoreboard=False, huntingContest=True), False, "unverified", True),
                (dict(scoreboard=True, huntingContest=False), True, "unverified", True),
                (None, False, "unverified", True)]:
            with self.subTest(tracking=tracking, required=required):
                evidence = self.run_stow_fixture(tracking, False, required)
                self.assertEqual(evidence["guestStow"]["status"], "verified")
                self.assertEqual((evidence["stow"]["entity"], evidence["afterStow"]["stage"]), (44, 5))
                self.assertEqual(evidence["animalScore"]["status"], status)
                self.assertEqual("error" in evidence, error)


if __name__ == "__main__":
    unittest.main()
