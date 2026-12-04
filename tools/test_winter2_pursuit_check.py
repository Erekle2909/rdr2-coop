import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import Mock, patch

import winter2_pursuit_check as check


def wolf(index, resolved=False):
    return dict(index=index, actor=81 + index, worldId=20 + index, model=123, shootable=not resolved,
                resolved=resolved, health=0 if resolved else 80, dead=resolved, credited=False, killedByArthur=False, trampled=False)


class Winter2Evidence(unittest.TestCase):
    def setUp(self):
        self.target = wolf(2)
        self.before = dict(thread=311, checkpointSerial=7, checkpoint=5, packStep=3, rideStep=1,
                           playerKills=1, fourthRequired=False, wolves=[wolf(0, True), wolf(1, True), self.target])
        self.last = dict(self.target, shootable=False, resolved=True, health=0, dead=True, credited=True, killedByArthur=True)
        self.after = dict(self.before, rideStep=2, packStep=4, playerKills=2, wolves=self.before["wolves"][:2] + [self.last])
        self.shot = dict(sequence=9, owner=1, entity=22, damage=80, dist=13)
        self.receipt = dict(ev="notice", kind="ConfirmedKill", **{"from": 1}, text="9 22")

    def observed(self, current=None, shot=None, receipt=None):
        return check.observed(self.before, current or self.after, self.target, shot or self.shot,
                              [self.receipt if receipt is None else receipt], 1)

    def test_final_wolf_for_both_authored_pack_sizes(self):
        self.assertEqual(check.choose(self.before), (self.target, True))
        self.assertEqual(self.observed(), self.receipt)
        four = dict(self.before, fourthRequired=True)
        self.assertEqual(check.choose(four), (self.target, False))
        four["wolves"] = four["wolves"][:2] + [wolf(2, True), wolf(3)]
        self.assertEqual(check.choose(four), (four["wolves"][3], True))
        after = dict(four, rideStep=2, packStep=4, playerKills=2,
                     wolves=four["wolves"][:3] + [dict(four["wolves"][3], **{k: self.last[k] for k in ("dead","credited","resolved","killedByArthur")})])
        receipt = dict(self.receipt, text="9 23")
        self.assertEqual(check.observed(four, after, four["wolves"][3], dict(self.shot, entity=23), [receipt], 1), receipt)

    def test_credit_source_counter_stages_and_exact_receipt_are_independent(self):
        for update in (dict(rideStep=1), dict(packStep=3), dict(playerKills=1)):
            self.assertIsNone(self.observed(dict(self.after, **update)))
        for field in ("resolved", "credited", "killedByArthur", "dead"):
            self.assertIsNone(self.observed(dict(self.after, wolves=self.before["wolves"][:2] + [dict(self.last, **{field: False})])))
        self.assertIsNone(self.observed(dict(self.after, wolves=self.before["wolves"][:2] + [dict(self.last, trampled=True)])))
        for receipt in (dict(self.receipt, text="8 22"), dict(self.receipt, text="9 21"),
                        dict(self.receipt, **{"from": 2}), dict(self.receipt, kind="Score"), {}):
            self.assertIsNone(self.observed(receipt=receipt))
        for field in ("sequence", "owner", "entity", "damage", "dist"):
            with self.subTest(field=field), self.assertRaises(RuntimeError):
                self.observed(shot=dict(self.shot, **{field: -1}))

    def test_restarts_replacements_and_multiple_kills_rejected(self):
        for changed in (dict(thread=312), dict(checkpointSerial=8), dict(checkpoint=6), dict(fourthRequired=True), dict(playerKills=3),
                        dict(wolves=self.before["wolves"][:2] + [dict(self.last, actor=419)]),
                        dict(wolves=self.before["wolves"][:2] + [dict(self.last, worldId=49)])):
            with self.subTest(changed=changed), self.assertRaises(RuntimeError):
                self.observed(dict(self.after, **changed))
        with self.assertRaises(RuntimeError):
            check.choose(dict(self.before, wolves=[wolf(0), dict(wolf(1), worldId=20)]))
        self.assertEqual(check.choose(dict(self.before, wolves=self.before["wolves"][1:])), (None, False))

    def test_one_body_shot_links_final_native_observation_to_this_guest(self):
        bot = Mock()
        bot.events = []
        def send(action):
            if action["cmd"] == "shoot":
                self.assertEqual(action, dict(cmd="shoot", target=22, damage=80))
                bot.events.append(self.receipt)
        bot.send.side_effect = send
        bot.wait_for.side_effect = [dict(npcs=[dict(id=22, model="0x7B", hp=100, flags="Animal", dist=10)]), self.shot]
        evidence = dict(setupShots=[])
        with patch.object(check, "snapshot", side_effect=[(self.before, 4), (self.before, 4), (self.after, 4)]) as read:
            check.run(bot, 1, 3, 4, 5, evidence)
        self.assertTrue(all(c.args == (1, 3, 4) for c in read.call_args_list))
        self.assertEqual(evidence["receipt"], self.receipt)
        self.assertEqual(evidence["setupShots"], [])

    def test_foreign_party_checkpoint_or_fail_screen_cannot_supply_observations(self):
        session = dict(role="host", myId=1, hostId=1, players=2, partyHost=True, partyId=4, partyMembers=[3])
        mission = dict(running="winter2", checkpoint=5, checkpointSerial=7)
        story = dict(running="winter2", failScreen=False, winter2Pursuit=self.before)
        for changed_session, changed_mission, changed_story in [
                (dict(partyMembers=[2]), {}, {}), (dict(partyId=5), {}, {}), (dict(players=3), {}, {}),
                ({}, dict(checkpoint=4), {}), ({}, dict(checkpointSerial=0), {}), ({}, {}, dict(failScreen=True))]:
            state = dict(session=dict(session, **changed_session), mission=dict(mission, **changed_mission))
            with patch.object(check, "call", side_effect=[state, dict(story, **changed_story)]), self.assertRaises(RuntimeError):
                check.snapshot(1, 3, 4)


class Winter2Replay(unittest.TestCase):
    def setUp(self):
        self.pair = dict(role="host", myId=1, hostId=1, players=2, partyHost=True, partyId=4, partyMembers=[3])
        self.game = dict(session=self.pair, mission=dict(running="winter2", checkpoint=0, checkpointSerial=1),
                         player=dict(control=True, dead=False, down=False),
                         screen=dict(cutscene=False, loading=False, fadingOut=False, fadedOut=False))
        self.key = (54, "first")
        self.story = dict(running="winter2", finished=89, failScreen=False, supportsReplayRequestId=True,
                          replay=dict(name="winter2", record=54, requestId="first", state="running", launcherRunning=False),
                          missions=[dict(name="winter2", replayable=True, record=54)],
                          winter2Pursuit=dict(thread=456, checkpoint=5, rideStep=0, packStep=0))
        self.route = dict(name="wnt2_ride_return", mount=100, javier=101, closest=3, leader=0, next=4, target=[5, 6, 7])
        self.bot = Mock()
        self.calls = []
        self.deadline = check.time.monotonic() + 60

    def bridge(self, verb, path, params=None):
        self.calls.append((verb, path, params))
        if path == "/state":
            return self.game
        if path == "/mission/story":
            return self.story
        self.fail(f"Unexpected request {path}")

    def stage(self, skip):
        with patch.object(check, "call", side_effect=self.bridge), patch.object(check, "skip_offered_checkpoint", side_effect=skip):
            return check.stage_replay(self.bot, 1, 3, 4, self.key, Path("."), self.deadline, Mock())

    def test_only_five_confirmed_native_legs_then_stop_before_pursuit(self):
        legs = []
        def advance(bot, name, source, dest, out, log, **opts):
            self.assertIs(bot, self.bot)
            self.assertEqual((name, source, dest), ("winter2", len(legs), len(legs) + 1))
            self.assertEqual(opts, dict(deadline=self.deadline, expected_party=4, replay_key=self.key))
            legs.append(source)
            self.game["mission"]["checkpoint"] = dest
        self.assertEqual(self.stage(advance), (456, 1))
        self.assertEqual(legs, list(range(5)))
        self.assertTrue(all(verb == "GET" for verb, _, _ in self.calls))
        self.bot.send.assert_not_called()

    def test_replaced_party_mission_wrong_destination_and_late_pursuit_abort(self):
        for change in ("party", "mission", "record", "new launch", "skipped too far", "backwards", "cleared"):
            with self.subTest(change=change):
                self.setUp()
                def advance(bot, name, source, dest, out, log, **opts):
                    self.game["mission"]["checkpoint"] = dest
                    if change == "party":
                        self.pair["partyId"] = 33
                    elif change == "mission":
                        self.story["running"] = "winter4"
                    elif change == "record":
                        self.story["replay"]["record"] = 55
                    elif change == "new launch":
                        self.story["replay"]["requestId"] = "replacement"
                    elif change == "skipped too far":
                        self.game["mission"]["checkpoint"] = 6
                    elif change == "backwards":
                        self.game["mission"]["checkpoint"] = source
                    elif dest == 5:
                        self.story["winter2Pursuit"]["packStep"] = 4
                with self.assertRaises(RuntimeError):
                    self.stage(advance)

    def test_motion_uses_only_the_live_return_route_while_the_pack_is_unresolved(self):
        pursuit = dict(self.story["winter2Pursuit"], rideRoute=self.route)
        self.assertIs(check.ride_target(pursuit), self.route)
        self.assertIsNone(check.ride_target(dict(pursuit, packStep=4)))
        for changed in [dict(mount=0), dict(javier=0), dict(name="wnt2_outbound"), dict(next=11),
                        dict(leader=-1), dict(closest=4), dict(target=[float("nan"), 1, 2])]:
            with self.subTest(changed=changed), self.assertRaises(RuntimeError):
                check.ride_target(dict(pursuit, rideRoute=dict(self.route, **changed)))
        pursuit.update(checkpointSerial=2, fourthRequired=False, wolves=[])
        with patch.object(check, "snapshot", side_effect=[(pursuit, 4), RuntimeError("next observation")]), \
                patch.object(check, "call") as bridge, patch.object(check.time, "sleep"):
            with self.assertRaisesRegex(RuntimeError, "next observation"):
                check.run(self.bot, 1, 3, 4, 30, {}, self.key)
        bridge.assert_called_once_with("POST", "/act/move", dict(x=5, y=6, z=7, speed=3))
        self.bot.send.assert_not_called()

    def test_cleanup_refuses_foreign_fail_screen(self):
        self.game["session"] = dict(self.pair, players=1)
        self.story.update(running="winter4", failScreen=True, failRecord=54)
        with patch.object(check, "call", side_effect=self.bridge), self.assertRaisesRegex(RuntimeError, "Another Story"):
            check.close_replay(1, 3, 4, self.key, 89)
        self.assertTrue(all(verb == "GET" for verb, _, _ in self.calls))
        self.story.update(running=None, failRecord=77)
        self.game["mission"]["running"] = None
        with patch.object(check, "call", side_effect=self.bridge), self.assertRaisesRegex(RuntimeError, "replaced"):
            check.close_replay(1, 3, 4, self.key, 89)
        self.assertTrue(all(verb == "GET" for verb, _, _ in self.calls))

    def test_cleanup_finishes_only_back_in_playable_solo_story(self):
        self.game["session"] = dict(self.pair, players=1)
        actions = []
        def bridge(verb, path, params=None):
            if verb == "GET":
                return self.bridge(verb, path)
            actions.append(path)
            self.game["mission"]["running"] = self.story["running"] = None
            self.story.update(failScreen=(path == "/mission/fail"), failRecord=54)
            return {}
        with patch.object(check, "call", side_effect=bridge), patch.object(check.time, "sleep"):
            check.close_replay(1, 3, 4, self.key, 89)
        self.assertEqual(actions, ["/mission/fail", "/mission/cancel"])

    def test_older_bridge_and_unfinished_story_cannot_queue_a_replay(self):
        self.game["mission"]["running"] = None
        self.story["running"] = None
        for change in [dict(supportsReplayRequestId=False), dict(missions=[])]:
            with self.subTest(change=change), self.assertRaises(RuntimeError):
                check.idle_replay(self.game, dict(self.story, **change))

    def test_changed_pursuit_instance_before_first_shot_aborts(self):
        pursuit = dict(self.story["winter2Pursuit"], checkpointSerial=6)
        with patch.object(check, "snapshot", return_value=(pursuit, 4)), self.assertRaisesRegex(RuntimeError, "restarted"):
            check.run(self.bot, 1, 3, 4, 12, {}, self.key, (456, 5))
        self.bot.send.assert_not_called()

    def test_idle_replay_keeps_one_guest_and_staging_cannot_pass(self):
        import story_sweeper
        self.game["mission"]["running"] = None
        self.story["running"] = None
        self.game["session"] = dict(self.pair, players=1)
        def create_guest(*args, **kwargs):
            self.game["session"] = self.pair
            self.bot.wait_for.side_effect = [dict(id=3, host=1), dict(partyId=4)]
            return self.bot
        def request(verb, path, params=None):
            if (verb, path, params) == ("POST", "/mission/replay", dict(name="winter2")):
                return dict(replaying="winter2", record=54, requestId="first")
            return self.bridge(verb, path, params)
        with TemporaryDirectory() as out, patch.object(check.bridge, "REPO", out), \
                patch("sys.argv", ["pursuit", "--replay"]), patch.object(check, "call", side_effect=request), \
                patch.object(story_sweeper, "backup_saves", return_value=["backup"]), \
                patch.object(check, "Bot", side_effect=create_guest) as bot, patch.object(check, "stage_replay", return_value=(456, 1)) as stage, \
                patch.object(check, "run", side_effect=RuntimeError("No confirmed guest kill")) as run, \
                patch.object(check, "close_replay") as close, patch("builtins.print"):
            self.assertEqual(check.main(), 1)
            result = json.loads(next(Path(out).rglob("result.json")).read_text())
        self.assertFalse(result["passed"])
        self.assertTrue(result["returnedToStory"])
        self.assertEqual(result["error"], "No confirmed guest kill")
        bot.assert_called_once()
        self.assertEqual(stage.call_args.args[:5], (self.bot, 1, 3, 4, self.key))
        self.assertEqual(run.call_args.args[:4], (self.bot, 1, 3, 4))
        self.assertEqual(run.call_args.args[-2:], (self.key, (456, 1)))
        close.assert_called_once_with(1, 3, 4, self.key, 89)
        self.bot.quit.assert_called_once()


if __name__ == "__main__":
    unittest.main()
