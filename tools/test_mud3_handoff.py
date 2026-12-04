import json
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


class HostReleaseTest(unittest.TestCase):
    def setUp(self):
        self.guests = [Mock(id=i) for i in (2, 3, 4)]
        self.record = Mock()

    def rows(self, distances, sequence):
        return [dict(id=g.id, hasState=True, stateSeq=sequence, heardAgeMs=15,
                     pos=[distance, 0, 0], puppet=g.id + 100, puppetPos=[distance, 0, 0],
                     puppetVisible=True, puppetAlpha=255, puppetFrozen=False, puppetDead=False,
                     sceneStaged=False, puppetDist=distance) for g, distance in zip(self.guests, distances)]

    def drive(self, frames, seats):
        with patch.object(check.time, "sleep"):
            check.check_host_release(self.guests[:seats - 1], 1, [0, 0, 0], Mock(side_effect=frames), self.record)
        return [call.kwargs["hostStandInRelease"] for call in self.record.call_args_list]

    def test_duo_trio_quad_inside_inclusive_boundary_need_no_bot_input(self):
        for seats in (2, 3, 4):
            with self.subTest(seats=seats):
                self.record.reset_mock()
                distances = [15, 4, 2][:seats - 1]
                frames = [self.rows(distances, seq) for seq in (65535, 65535, 0)]
                evidence = self.drive(frames, seats)
                self.assertEqual([e["phase"] for e in evidence], ["beforeBotMove"])
                self.assertTrue(evidence[0]["grouped"])
                self.assertEqual([p["stateSeq"] for p in evidence[0]["peers"]], [0] * (seats - 1))
                for guest in self.guests:
                    guest.ask.assert_not_called()

    def test_only_missing_seat_is_assisted_and_both_measurements_are_kept(self):
        before = self.rows([15, 16, 3], 4)
        before[1]["puppetFrozen"] = True
        after = self.rows([15, 5, 3], 5)
        after[1]["pos"] = [3, 3, 0]
        frames = [self.rows([15, 16, 3], 3), before, after]
        evidence = self.drive(frames, 4)
        self.assertEqual([e["phase"] for e in evidence], ["beforeBotMove", "botMoveIssued", "afterBotMove"])
        self.assertFalse(evidence[0]["grouped"])
        self.assertTrue(evidence[0]["peers"][1]["puppetFrozen"])
        self.assertEqual(evidence[0]["peers"][1]["puppetPos"], [16, 0, 0])
        self.assertEqual(evidence[2]["assistedGuests"], [3])
        self.assertTrue(evidence[2]["grouped"])
        self.guests[1].ask.assert_called_once()
        self.guests[0].ask.assert_not_called()
        self.guests[2].ask.assert_not_called()

    def test_stale_incomplete_and_foreign_samples_never_authorize_a_move(self):
        start = self.rows([8], 4)
        for changed in (dict(stateSeq=4), dict(heardAgeMs=8000), dict(id=4), dict(puppet=0),
                        dict(puppetFrozen=None), dict(puppetPos=None)):
            sample = dict(self.rows([8], 5)[0], **changed)
            with self.subTest(changed=changed), patch.object(check.time, "monotonic", side_effect=[0, 0, 20]), self.assertRaises(RuntimeError):
                self.drive([start, [sample]], 2)
            self.guests[0].ask.assert_not_called()


class MarkerCleanupTest(unittest.TestCase):
    def setUp(self):
        self.idle = dict(record=7, stageRecord=-1, flowState=1, candidateCount=4, candidateSlot=2, processId=45, pauseMenu=False,
                         candidateFlags=5, candidateKind=1, candidateRow=6, launchHeld=False,
                         mainRunning=False, introRunning=True, introState=3, gameMode=-1)
        self.pending = dict(self.idle, introState=7, candidateFlags=2053)
        self.main = dict(self.idle, stageRecord=7, flowState=3, mainRunning=True, introRunning=False)
        self.calls = []
        self.cancel = Mock(return_value=True)
        self.record = Mock()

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
              patch.object(check.time, "monotonic", lambda: frame * 2), patch.object(check, "request_cancel_menu", self.cancel)):
            check.stop_marker(12, self.idle, self.record)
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
        self.cancel.side_effect = lambda pid, verify: pid == 45 and verify()
        modal = (None, True, dict(self.main, mainRunning=False))
        self.drive([("mudtown3", False, self.main), modal, modal, (None, False, self.idle)])
        self.assertEqual(self.calls, [("/mission/fail", {"expectedMission": "mudtown3"})])
        self.cancel.assert_called_once()
        self.assertEqual([row.kwargs["markerCleanup"] for row in self.record.call_args_list],
                         ["requested native Cancel Mission", "native cancellation settled"])

    def test_request_does_not_count_as_cleanup_while_the_menu_remains_open(self):
        modal = (None, True, dict(self.main, mainRunning=False))
        with self.assertRaisesRegex(RuntimeError, "marker cleanup unverified"):
            self.drive([("mudtown3", False, self.main), modal])
        self.cancel.assert_called_once()
        last = self.record.call_args.kwargs
        self.assertEqual(last["markerCleanup"], "unverified")
        self.assertTrue(last["cancelRequested"] and last["failScreen"])

    def test_unowned_fail_or_replaced_record_or_process_never_sends_cancel(self):
        modal = dict(self.main, mainRunning=False)
        for prefix, handoff in [([], modal), ([("mudtown3", False, self.main)], dict(modal, stageRecord=8)),
                                ([("mudtown3", False, self.main)], dict(modal, processId=93))]:
            with self.subTest(handoff=handoff, prefix=prefix), self.assertRaisesRegex(RuntimeError, "cleanup"):
                self.drive(prefix + [(None, True, handoff)])
            self.cancel.assert_not_called()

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
                check.request_cancel_menu(45, Mock(return_value=True))
            window.capture.assert_not_called()
            window.user32.mouse_event.assert_not_called()
            window.user32.keybd_event.assert_not_called()

    def test_cancel_holds_bound_control_and_releases_on_focus_loss(self):
        words = [dict(text=word, x=x, y=10, width=40, height=14)
                 for word, x in zip(("Retry", "Checkpoint", "Cancel", "Mission"), (10, 54, 180, 226))]
        for case in ("normal", "lost focus", "changed offer", "held key", "no label"):
            with self.subTest(case=case):
                elapsed = 0
                def sleep(duration):
                    nonlocal elapsed
                    elapsed += duration
                window = Mock(last_method="dxgi")
                window.find.return_value = 81
                window.capture.return_value.width = 800
                window.capture.return_value.height = 600
                u = window.user32
                u.GetForegroundWindow.side_effect = lambda: 99 if case == "lost focus" and elapsed >= .1 else 81
                u.GetWindowThreadProcessId.side_effect = lambda hwnd, out: setattr(out._obj, "value", 45)
                def rect(hwnd, out):
                    out._obj.right, out._obj.bottom = 800, 600
                    return 1
                u.GetWindowRect.side_effect = rect
                u.GetAsyncKeyState.return_value = 0x8000 if case == "held key" else 0
                u.MapVirtualKeyW.return_value = 14
                verify = Mock(return_value=case != "changed offer")
                events = []
                u.keybd_event.side_effect = lambda *args: events.append((args, elapsed))
                with (patch.dict(sys.modules, winshot=window),
                      patch.object(check.subprocess, "CREATE_NO_WINDOW", 0, create=True),
                      patch.object(check.subprocess, "check_output", return_value=json.dumps(words if case != "no label" else [])),
                      patch.object(check.time, "monotonic", lambda: elapsed), patch.object(check.time, "sleep", sleep)):
                    if case in ("lost focus", "changed offer", "held key"):
                        error = {"lost focus": "foreground", "changed offer": "offer changed", "held key": "already held"}[case]
                        with self.assertRaisesRegex(RuntimeError, error):
                            check.request_cancel_menu(45, verify)
                    else:
                        self.assertEqual(check.request_cancel_menu(45, verify), case == "normal")
                if case in ("normal", "lost focus"):
                    verify.assert_called_once_with()
                    u.GetAsyncKeyState.assert_called_once_with(0x08)
                    self.assertEqual([args for args, _ in events], [(0x08, 14, 0, 0), (0x08, 14, 2, 0)])
                    held = events[1][1] - events[0][1]
                    if case == "normal":
                        self.assertAlmostEqual(held, 1.6, delta=.026)
                    else:
                        self.assertLess(held, 1.6)
                else:
                    self.assertEqual(events, [])
                u.mouse_event.assert_not_called()
                u.SetCursorPos.assert_not_called()


if __name__ == "__main__":
    unittest.main()
