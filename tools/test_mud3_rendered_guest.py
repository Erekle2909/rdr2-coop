import copy
import unittest

from observe_mud3_guest import GuestRun, opening_wagon_goal, same_goals


class GuestObservations(unittest.TestCase):
    def setUp(self):
        self.run = GuestRun()
        screen = dict(cutscene=False, cutsceneName=None, fadedOut=False, fadingOut=False, fadingIn=False, loading=False)
        mission = dict(running="mudtown3", checkpoint=0, objectives=[[-354.75, 795.64, 116.22]],
                       checkpointSerial=7, wagonPos=[-100, -25, 96], objectiveText="Ride to Valentine")
        player = dict(handle=1234, pos=[1, 2, 3], visible=True, control=True, down=False, dead=False)
        self.host = dict(ok=True, session=dict(role="host", myId=1, hostId=1, partyId=42, partyHost=True, partyMembers=[2]),
                         screen=dict(screen, hostSceneRun=11), mission=mission, player=player)
        self.guest = dict(ok=True, session=dict(role="guest", myId=2, hostId=1, partyId=42, partyMember=True),
                          screen=dict(screen, mud3Starts=0, hostCheckpointSerial=7), mission=copy.deepcopy(mission), player=copy.deepcopy(player))
        self.step(0)

    def step(self, t):
        return self.run.sample(self.host, self.guest, t)

    def intro(self, t, mode):
        self.host["screen"].update(cutscene=True, cutsceneName="MUD3_INT")
        self.guest["screen"].update(mud3Starts=1, guestScene=dict(label="MUD3_INT", run=11, ended=False, sequence=t*4,
                                        playing=mode == "native", hostInCast=mode == "native", waitingScreen=mode == "wait", sceneTime=t))
        return self.step(t)

    def release(self, mode="native"):
        for t in range(1, 10):
            self.assertFalse(self.intro(t, mode))
        self.host["screen"]["cutscene"] = False
        self.guest["screen"]["guestScene"].update(ended=True, sequence=42, playing=False, hostInCast=False, waitingScreen=False)
        self.assertFalse(self.step(10))
        self.assertEqual(7, self.run.old_serial)

    def test_native_and_real_waiting_cover_are_distinct(self):
        self.release()
        self.assertGreater(self.run.seconds["playback"], 7)
        self.assertEqual(self.run.seconds["waitingScreen"], 0)
        self.guest["screen"]["hostCheckpointSerial"] = self.host["mission"]["checkpointSerial"] = 8
        self.assertFalse(self.step(12))
        self.assertTrue(self.step(14.1))

    def test_wagon_must_exist_and_destination_must_be_valentine(self):
        mission = self.host["mission"]
        self.assertTrue(opening_wagon_goal(mission))
        self.assertFalse(opening_wagon_goal(dict(mission, wagonPos=None)))
        self.assertFalse(opening_wagon_goal(dict(mission, objectives=[mission["wagonPos"]])))

    def test_retry_restores_opening_objective_text_on_both_clients(self):
        self.release()
        self.guest["screen"]["hostCheckpointSerial"] = self.host["mission"]["checkpointSerial"] = 8
        for t, host_text, guest_text in [(12, "", ""), (15, "Later objective", "Later objective"),
                                          (18, "Ride to Valentine", "Later objective")]:
            self.host["mission"]["objectiveText"] = host_text
            self.guest["mission"]["objectiveText"] = guest_text
            self.assertFalse(self.step(t))
            self.assertIsNone(self.run.settled)
        self.guest["mission"]["objectiveText"] = "Ride to Valentine"
        self.assertFalse(self.step(19))
        self.assertTrue(self.step(21))

    def test_full_fallback_can_satisfy_presentation(self):
        self.release("wait")
        self.assertGreater(self.run.seconds["waitingScreen"], 7)
        self.assertEqual(self.run.seconds["playback"], 0)

    def test_one_cover_frame_cannot_cover_a_blank_intro(self):
        self.intro(1, "wait")
        self.intro(2, "blank")
        with self.assertRaises(ValueError):
            self.intro(3, "blank")

    def test_silent_native_scene_without_its_host_fails(self):
        self.intro(1, "native")
        self.guest["screen"]["guestScene"]["hostInCast"] = False
        self.step(2)
        with self.assertRaises(ValueError):
            self.step(3)

    def test_frozen_native_time_fails(self):
        self.intro(1, "native")
        for t in (2, 3):
            self.step(t)
        with self.assertRaises(ValueError):
            self.step(4)

    def test_foreign_party_and_same_game_fail(self):
        for change in [dict(partyId=43), dict(hostId=3), dict(myId=1), dict(role="host"), dict(partyMember=False)]:
            guest = dict(self.guest, session=dict(self.guest["session"], **change))
            with self.subTest(change=change), self.assertRaises(ValueError):
                self.run.sample(self.host, guest, 1)

    def test_retry_needs_current_serial_goals_position_and_control(self):
        self.release()
        self.host["mission"]["checkpointSerial"] = 8
        self.assertFalse(self.step(12))
        self.guest["screen"]["hostCheckpointSerial"] = 8
        for group, key, bad in [("player", "control", False), ("player", "visible", False), ("player", "pos", [120, 2, 3]),
                                ("mission", "objectives", [[20, 2, 3]]), ("screen", "loading", True)]:
            original = self.guest[group][key]
            self.guest[group][key] = bad
            self.assertFalse(self.step(13))
            self.guest[group][key] = original
        self.guest["screen"]["mud3Starts"] = 2
        with self.assertRaises(ValueError):
            self.step(14)

    def test_zero_or_unrelated_serial_and_duplicate_goal(self):
        self.release()
        self.guest["screen"]["hostCheckpointSerial"] = self.host["mission"]["checkpointSerial"] = 0
        self.assertFalse(self.step(12))
        self.guest["screen"]["hostCheckpointSerial"] = self.host["mission"]["checkpointSerial"] = 12
        with self.assertRaises(ValueError):
            self.step(13)
        self.assertFalse(same_goals([[1, 0, 0], [1.5, 0, 0]], [[1, 0, 0], [90, 0, 0]]))


if __name__ == "__main__":
    unittest.main()
