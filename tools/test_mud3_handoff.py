import sys
import unittest
from unittest.mock import Mock, patch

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
        self.idle = dict(record=7, stageRecord=-1, flowState=1, candidateCount=4, candidateSlot=2, processId=45, pauseMenu=False,
                         candidateFlags=5, candidateKind=1, candidateRow=6, launchHeld=False,
                         mainRunning=False, introRunning=True, introState=3, gameMode=-1)
        self.pending = dict(self.idle, introState=7, candidateFlags=2053)
        self.main = dict(self.idle, stageRecord=7, flowState=3, mainRunning=True, introRunning=False)
        self.calls = []
        self.click = Mock(return_value=True)

    def drive(self, frames):
        frame = 0
        def call(method, path, args=None):
            nonlocal frame
            if method == "POST":
                self.calls.append((path, args))
                return {"ok": True, "failing": "mudtown3"}
            if path == "/mission/story":
                frame += 1
            script, menu, handoff = frames[min(frame - 1, len(frames) - 1)]
            if path == "/mission/story":
                return dict(running=script, failScreen=menu, finished=12,
                            failChoices=dict(message=1234, skip=False, nextCheckpoint=1) if menu else None)
            if path == "/mission/mud3-handoff":
                return handoff
            if path == "/state":
                return dict(session=dict(role="host", players=1, hostId=1, myId=1, partyId=9),
                            mission=dict(running=script, checkpoint=0, checkpointSerial=2),
                            player=dict(dead=False, down=False, visible=True, control=True),
                            screen=dict(cutscene=False, loading=False, fadedOut=False))
            self.fail(path)

        with (patch.object(check, "call", call), patch.object(check.time, "sleep"),
              patch.object(check.time, "monotonic", lambda: frame * 2), patch.object(check, "click_cancel_menu", self.click)):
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

    def test_owned_fail_survives_named_thread_exit_and_revalidates_before_native_cancel(self):
        self.click.side_effect = lambda pid, verify: pid == 45 and verify()
        modal = (None, True, dict(self.main, mainRunning=False))
        self.drive([("mudtown3", False, self.main), modal, modal, (None, False, self.idle)])
        self.assertEqual(self.calls, [("/mission/fail", {"expectedMission": "mudtown3"})])
        self.click.assert_called_once()

    def test_unowned_fail_or_replaced_record_or_process_never_clicks(self):
        modal = dict(self.main, mainRunning=False)
        for prefix, handoff in [([], modal), ([("mudtown3", False, self.main)], dict(modal, stageRecord=8)),
                                ([("mudtown3", False, self.main)], dict(modal, processId=93))]:
            with self.subTest(handoff=handoff, prefix=prefix), self.assertRaisesRegex(RuntimeError, "cleanup"):
                self.drive(prefix + [(None, True, handoff)])
            self.click.assert_not_called()

    def test_requires_exact_fail_buttons_in_the_same_line(self):
        def word(text, x, y=10):
            return dict(text=text, x=x, y=y, width=40, height=14)
        words = [word("RETRY", 10), word("CHECKPOINT", 54), word("CANCEL", 180), word("MISSION", 226)]
        self.assertEqual(check.cancel_button(words), (223, 17))
        self.assertIsNone(check.cancel_button(words[2:]))
        self.assertIsNone(check.cancel_button(words[:3] + [word("MISSION", 226, 40)]))

    def test_foreground_and_process_checked_before_any_capture_or_input(self):
        for pid, focus in ((46, 81), (45, 82)):
            window = Mock()
            window.find.return_value = 81
            window.user32.GetForegroundWindow.return_value = focus
            window.user32.GetWindowThreadProcessId.side_effect = lambda hwnd, out: setattr(out._obj, "value", pid)
            with patch.dict(sys.modules, winshot=window), self.assertRaisesRegex(RuntimeError, "foreground"):
                check.click_cancel_menu(45, Mock(return_value=True))
            window.capture.assert_not_called()
            window.user32.mouse_event.assert_not_called()


if __name__ == "__main__":
    unittest.main()
