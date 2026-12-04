import unittest
from unittest.mock import patch

import mud3_scene_check as check
from mud3_scene_check import handoff_status, opening_deadline


class Mud3HandoffTest(unittest.TestCase):
    def setUp(self):
        self.pending = dict(flowState=1, candidateCount=4, candidateSlot=2, candidateFlags=1,
                            candidateKind=1, candidateRow=6, launchHeld=False, mainRunning=False)

    def test_completed_scene_without_main_within_connected_sample(self):
        self.assertIn("launch request bit is clear", handoff_status(self.pending))
        self.assertIn("candidate is absent", handoff_status(dict(self.pending, candidateSlot=-1)))
        self.assertIn("candidate count is invalid", handoff_status(dict(self.pending, candidateCount=16)))

    def test_state_two_bypasses_row_and_request_checks_but_requires_candidate(self):
        pending = dict(self.pending, flowState=2, launchHeld=True, candidateFlags=0)
        self.assertIn("main thread pending", handoff_status(pending))
        self.assertIn("candidate is absent", handoff_status(dict(pending, candidateSlot=-1)))

    def test_late_main_and_native_launch_gate(self):
        self.assertIn("main thread running", handoff_status(dict(self.pending, mainRunning=True)))
        self.assertIn("holds launch", handoff_status(dict(self.pending, launchHeld=True)))
        self.assertIn("short_update gate", handoff_status(dict(self.pending, flowFlags=2048)))
        self.assertIn("main thread pending", handoff_status(dict(self.pending, candidateFlags=2049)))

    def test_main_wagon_and_unfinished_cast_are_reported_separately(self):
        actors = [dict(slot=i, setupComplete=i != 11) for i in (0, 1, 2, 3, 11)]
        sample = dict(self.pending, mainRunning=True, mainLocalsStatus="read", mainWagonStatus="valid",
                      mainWagon={"handle": 38, "driver": 0}, mainCast=actors)
        self.assertIn("wagon 38", handoff_status(sample))
        self.assertIn("setup pending at cast slots 11", handoff_status(sample))
        actors[-1]["setupComplete"] = True
        self.assertIn("five cast setup flags set", handoff_status(sample))
        self.assertIn("wagon unassigned", handoff_status(dict(sample, mainWagonStatus="unassigned")))

    def test_failed_read_never_reports_missing_wagon_or_incomplete_actors(self):
        sample = dict(self.pending, mainRunning=True, mainLocalsStatus="thread mismatch")
        self.assertIn("thread mismatch", handoff_status(sample))
        self.assertNotIn("wagon", handoff_status(sample))
        self.assertNotIn("setup pending", handoff_status(sample))

    def test_late_success_keeps_original_deadline_failed(self):
        self.assertIsNone(opening_deadline(199.5, False))
        self.assertEqual(opening_deadline(199.5, True), "passed")
        self.assertEqual(opening_deadline(200.1, False), "missed")
        self.assertEqual(opening_deadline(275, True), "missed")


class MarkerCleanupTest(unittest.TestCase):
    def setUp(self):
        self.idle = dict(record=7, stageRecord=-1, flowState=1, candidateCount=4, candidateSlot=2,
                         candidateFlags=5, candidateKind=1, candidateRow=6, launchHeld=False,
                         mainRunning=False, introRunning=True, introState=3, gameMode=-1)
        self.pending = dict(self.idle, introState=7, candidateFlags=2053)
        self.main = dict(self.idle, stageRecord=7, flowState=3, mainRunning=True, introRunning=False)
        self.calls = []

    def drive(self, frames):
        frame = 0
        def call(method, path, args=None):
            nonlocal frame
            if method == "POST":
                self.calls.append((path, args))
                return {"ok": True}
            if path == "/mission/story":
                frame += 1
            script, menu, handoff = frames[min(frame - 1, len(frames) - 1)]
            if path == "/mission/story":
                return dict(running=script, failScreen=menu, finished=12)
            if path == "/mission/mud3-handoff":
                return handoff
            if path == "/state":
                return dict(session=dict(role="host", players=1), player=dict(dead=False, down=False, visible=True, control=True),
                            screen=dict(cutscene=False, loading=False, fadedOut=False))
            self.fail(path)

        with patch.object(check, "call", call), patch.object(check.time, "sleep"), patch.object(check.time, "monotonic", lambda: frame * 2):
            check.stop_marker(12, self.idle, lambda **kwargs: None)
        return frame

    def test_delayed_main_after_guest_exit_is_cancelled_and_settled(self):
        frames = [(None, False, self.pending), (None, False, self.pending), ("mudtown3", False, self.main),
                  ("mudtown3", True, self.main), (None, False, self.idle)]
        self.assertGreaterEqual(self.drive(frames), 5)
        self.assertEqual(self.calls, [("/mission/fail", {"expectedMission": "mudtown3"}),
                                      ("/mission/cancel", {"expectedMission": "mudtown3"})])

    def test_pending_intro_or_missing_local_cannot_count_as_idle(self):
        for changed in (self.pending, dict(self.idle, introState=4), dict(self.idle, candidateFlags=2053),
                        dict(self.idle, introState=None), dict(self.idle, flowState=2)):
            with self.subTest(changed=changed), self.assertRaisesRegex(RuntimeError, "marker cleanup unverified"):
                self.drive([(None, False, changed)])
        self.assertEqual(self.calls, [])

    def test_unrelated_mission_fail_menu_is_never_touched(self):
        with self.assertRaisesRegex(RuntimeError, "unrelated"):
            self.drive([("winter1", True, self.main)])
        self.assertEqual(self.calls, [])

    def test_baseline_can_return_with_reordered_candidates(self):
        self.assertGreaterEqual(self.drive([(None, False, self.pending), (None, False, dict(self.idle, candidateSlot=0))]), 2)
        self.assertEqual(self.calls, [])


if __name__ == "__main__":
    unittest.main()
