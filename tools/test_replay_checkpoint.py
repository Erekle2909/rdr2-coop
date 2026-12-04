"""Offline checks for the native replay fixture's source, destination and input guards."""
import json
from io import BytesIO
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import Mock, patch

from PIL import Image, ImageDraw

import checkpoint_focus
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
        self.replay_skip = None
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
            value = {"failScreen": self.failed, "running": self.running(),
                     "replay": {"name": "hunting1", "record": 22, "requestId": "first", "state": "running"}}
            if self.cp == self.destination:
                value.update(self.destination_story)
            if self.failed:
                value["failRecord"] = 22
                value["failChoices"] = dict(message=self.attempt, skip=self.attempt >= 3, nextCheckpoint=self.destination)
                if self.replay_skip:
                    value["replaySkip"] = self.replay_skip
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

    def run_fixture(self, press, covered=False, **options):
        rows = []
        def button(action, out, cp, verify, deadline, *, verify_covered_skip=None):
            if covered and action == "Skip":
                self.assertIsNotNone(verify_covered_skip)
                verify = verify_covered_skip
            return press(action, out, cp, verify, deadline)
        with patch.object(fixture, "call", side_effect=self.game), patch.object(fixture, "press_button", side_effect=button):
            fixture.skip_offered_checkpoint(self.guest, "hunting1", 1, 2, Path("."), lambda **fields: rows.append(fields), **options)
        return rows

    def test_two_retries_and_the_offered_destination(self):
        rows = self.run_fixture(self.press)
        self.assertEqual([r["failure"] for r in rows if "offered" in r], [1, 2, 3])
        self.assertEqual(self.requests.count(("POST", "/mission/retry-checkpoint")), 2)
        self.assertEqual(rows[-1]["restoredCheckpoint"], 2)
        self.assertEqual([r["restoredSerial"] for r in rows if "retriedCheckpoint" in r], [2, 3])

    def test_pinned_replay_and_party_before_first_failure_and_after_skip(self):
        for options in [dict(expected_party=8), dict(replay_key=(23, "first")), dict(replay_key=(22, "replacement"))]:
            with self.subTest(options=options), self.assertRaises(RuntimeError):
                self.run_fixture(self.press, **options)
            self.guest.send.assert_not_called()
        self.destination_story = dict(replay=dict(name="hunting1", record=22, requestId="replacement", state="running"))
        with self.assertRaisesRegex(RuntimeError, "original native replay"):
            self.run_fixture(self.press, replay_key=(22, "first"), expected_party=9)

    def test_native_thread_ends_while_its_fail_offer_is_still_open(self):
        self.absent_on = {1, 3}
        rows = self.run_fixture(self.press)
        self.assertEqual([r["runningOnOffer"] for r in rows if "offered" in r], [None, "hunting1", None])
        self.assertEqual(self.requests.count(("POST", "/mission/retry-checkpoint")), 1)
        self.assertEqual(rows[-1]["restoredCheckpoint"], 2)

    def test_covered_skip_requires_the_current_replays_exact_source_and_native_offer(self):
        expected = dict(mission="hunting1", record=22, source=1, next=2, message=3, party=9, host=1, guest=2)
        for change in (None, {"record": 21}, {"mission": "mudtown2"}, {"source": 0}, {"next": 3}, {"message": 2},
                       {"party": 10}, {"host": 2}, {"guest": 3}, {}):
            self.setUp()
            self.replay_skip = dict(expected, **change) if change is not None else None
            with self.subTest(change=change):
                if change == {}:
                    self.assertEqual(self.run_fixture(self.press, covered=True)[-1]["restoredCheckpoint"], 2)
                else:
                    with self.assertRaisesRegex(RuntimeError, "same active native replay"):
                        self.run_fixture(self.press, covered=True)
                    self.assertEqual(self.cp, 1)
                    self.assertEqual(self.guest.send.call_args.args[0], {"cmd": "up"})

    def test_withdrawn_native_skip_never_uses_the_displayed_key(self):
        game = self.game
        def withdraw(action, out, cp, verify, deadline):
            def no_skip(method, path, deadline):
                state = game(method, path, deadline)
                if path == "/mission/story" and state.get("failChoices"):
                    state["failChoices"]["skip"] = False
                return state
            with patch.object(fixture, "call", side_effect=no_skip):
                verify()
            self.fail("pressed an unoffered skip")
        with self.assertRaisesRegex(RuntimeError, "Native fail offer changed"):
            self.run_fixture(withdraw, covered=True)
        self.assertEqual(self.cp, 1)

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

class CheckpointKeyTest(unittest.TestCase):
    def menu(self, hint):
        image = Image.new("L", (240, 100))
        draw = ImageDraw.Draw(image)
        x, y = 130, 28
        width = 45 if hint in ("right shift", "left shift", "shift", "P shift", "backspace") else 30
        draw.rectangle((x, y, x + width - 1, y + 28), fill=255)
        def line(points, thickness=2):
            draw.line([(x + a, y + b) for a, b in points], fill=0, width=thickness)
        if hint == "enter":
            draw.rectangle((x + 24, y + 8, x + 25, y + 19), fill=0)
            draw.rectangle((x + 6, y + 18, x + 25, y + 19), fill=0)
            draw.polygon([(x + 5, y + 18), (x + 10, y + 14), (x + 10, y + 21)], fill=0)
        elif hint == "backspace":
            line([(5, 15), (39, 15)])
            line([(11, 12), (5, 15), (11, 18)])
        elif hint.endswith("shift"):
            line([(25, 13), (31, 7), (37, 13), (34, 13), (34, 19), (27, 19), (27, 13), (25, 13)], 1)
            line([(25, 12), (30, 7), (32, 7), (37, 12)], 1)
            line([(28, 13), (28, 19)], 1)
            if hint == "left shift":
                line([(10, 8), (10, 17), (14, 17)])
            elif hint in ("right shift", "P shift"):
                draw.rectangle((x + 10, y + 8, x + 11, y + 17), fill=0)
                line([(10, 8), (14, 8), (14, 13), (10, 13)], 1)
                if hint == "right shift":
                    line([(11, 13), (14, 17)], 1)
        return image

    def words(self, action):
        return [dict(text=action, x=7, y=33, width=30, height=18),
                dict(text="Checkpoint", x=42, y=33, width=78, height=18)]

    def test_only_the_adjacent_displayed_binding_qualifies(self):
        for action in ("Retry", "Skip"):
            for hint in ("enter", "right shift", "left shift", "shift", "P shift", "backspace", "blank"):
                with self.subTest(action=action, hint=hint):
                    valid = (action, hint) in (("Retry", "enter"), ("Skip", "right shift"))
                    self.assertEqual(fixture.matches_keycap(self.menu(hint), self.words(action)[1], action), valid)
            distant = dict(self.words(action)[1], x=3)
            self.assertFalse(fixture.matches_keycap(self.menu("enter" if action == "Retry" else "right shift"), distant, action))

    def test_window_capture_targets_the_verified_hwnd_and_avoids_desktop_focus_helpers(self):
        window, stream = Mock(), BytesIO()
        self.menu("right shift").save(stream, format="PNG")
        with patch.object(fixture.shutil, "which", return_value="ffmpeg"), \
                patch.object(fixture.subprocess, "check_output", return_value=stream.getvalue()) as ffmpeg:
            image = fixture.checkpoint_frame(window, 0x1234567, (0, 0, 240, 100), None)
        self.assertTrue(fixture.matches_keycap(image, self.words("Skip")[1], "Skip"))
        args = ffmpeg.call_args.args[0]
        self.assertIn("gfxcapture=hwnd=19088743:capture_border=0:capture_cursor=0:display_border=0,hwdownload,format=bgra", args)
        self.assertEqual(args[args.index("-frames:v") + 1], "1")
        window.foreground_dxgi.assert_not_called()
        window.capture.assert_not_called()
        window.raise_window.assert_not_called()

    def test_unavailable_or_invalid_window_frame_requires_fresh_foreground_dxgi(self):
        window = Mock()
        window.foreground_dxgi.return_value = None
        with patch.object(fixture.shutil, "which", return_value="ffmpeg"), \
                patch.object(fixture.subprocess, "check_output", return_value=b"no frame"), \
                self.assertRaisesRegex(RuntimeError, "fresh checkpoint frame"):
            fixture.checkpoint_frame(window, 81, (-10, 10, 230, 110), None)
        window.foreground_dxgi.assert_called_once_with(81, (-10, 10, 230, 110))
        window.capture.assert_not_called()
        window.raise_window.assert_not_called()

    def test_native_capture_errors_identify_both_backends_without_focus_changes(self):
        window = Mock()
        window.foreground_dxgi.side_effect = RuntimeError("dxcam could not identify the game monitor")
        error = fixture.subprocess.CalledProcessError(2, ["ffmpeg"], stderr=b"graphics device unavailable")
        with patch.object(fixture.shutil, "which", return_value="ffmpeg"), \
                patch.object(fixture.subprocess, "check_output", side_effect=error), \
                self.assertRaisesRegex(RuntimeError, "gfxcapture exited 2: graphics device unavailable.*game monitor"):
            fixture.checkpoint_frame(window, 81, (0, 0, 240, 100), None)
        window.raise_window.assert_not_called()

    def test_only_foreground_timeout_can_hand_off_for_an_exact_window_frame(self):
        window, frame = Mock(), Image.new("RGB", (240, 100))
        window.user32.GetForegroundWindow.return_value = 81
        window.foreground_dxgi.return_value = None
        probe = Mock()
        compose = Mock(side_effect=lambda capture: capture(probe))
        timeout = fixture.subprocess.TimeoutExpired(["ffmpeg"], 4)
        with patch.object(fixture.shutil, "which", return_value="ffmpeg"), \
                patch.object(fixture, "window_png", side_effect=[timeout, frame]) as read:
            self.assertIs(fixture.checkpoint_frame(window, 81, (0, 0, 240, 100), None, compose), frame)
        self.assertEqual(read.call_args_list[0].args, read.call_args_list[1].args[:2])
        self.assertIn("gfxcapture=hwnd=81:", " ".join(read.call_args.args[0]))
        self.assertIs(read.call_args.args[-1], probe)
        compose.assert_called_once()
        compose.reset_mock()
        with patch.object(fixture.shutil, "which", return_value=None), self.assertRaisesRegex(RuntimeError, "not found"):
            fixture.checkpoint_frame(window, 81, (0, 0, 240, 100), None, compose)
        compose.assert_not_called()

    def test_owned_handoff_aborts_on_foreign_focus_input_replacement_or_offer_change(self):
        for case in ("success", "foreign", "input", "replaced", "denied", "offer changed", "capture error"):
            with self.subTest(case=case):
                game, owned, other = 81, 102, 92
                foreground = [game]
                pid_ok, input_ok = [True], [True]
                u, helper = Mock(), Mock(hwnd=owned)
                helper.unchanged.side_effect = lambda: input_ok[0]
                u.GetForegroundWindow.side_effect = lambda: foreground[0]
                def activate(window):
                    if case == "denied":
                        return False
                    foreground[0] = window
                    return True
                u.SetForegroundWindow.side_effect = activate
                def capture(guard):
                    self.assertEqual(foreground[0], owned)
                    guard()
                    if case == "foreign":
                        foreground[0] = other
                    if case == "input":
                        input_ok[0] = False
                    if case == "replaced":
                        pid_ok[0] = False
                    if case == "capture error":
                        raise RuntimeError("capture error")
                    guard()
                    return "original HWND frame"
                verify = Mock(side_effect=[None, RuntimeError("offer changed")] if case == "offer changed" else None)
                def run():
                    return checkpoint_focus.capture_while_composed(u, game, (0, 0, 240, 100), float("inf"),
                                                                 lambda: pid_ok[0], verify, capture)
                with patch.object(checkpoint_focus, "ToolWindow", return_value=helper):
                    if case == "success":
                        self.assertEqual(run(), "original HWND frame")
                    else:
                        with self.assertRaises(RuntimeError):
                            run()
                helper.close.assert_called_once()
                self.assertEqual(verify.call_count, 2 if case in ("success", "offer changed") else 1)
                expected = [owned, game] if case in ("success", "capture error", "offer changed") else [owned]
                self.assertEqual([c.args[0] for c in u.SetForegroundWindow.call_args_list], expected)
                if case == "foreign":
                    self.assertEqual(foreground[0], other)
                u.keybd_event.assert_not_called()
                u.mouse_event.assert_not_called()

    def test_only_the_clipped_label_beside_the_other_native_fail_options_qualifies(self):
        words = [dict(text=t, x=x, width=w, y=y, height=h) for t, x, w, y, h in (
            ("HECKPOINT", 12, 108, 36, 15), ("RETRY", 200, 40, 33, 18), ("CHECKPOINT", 246, 80, 33, 18),
            ("CANCEL", 390, 40, 33, 18), ("MISSION", 436, 56, 33, 18))]
        def image(skip, retry):
            picture = Image.new("L", (560, 100))
            picture.paste(self.menu(skip).crop((130, 28, 175, 57)), (130, 28))
            picture.paste(self.menu(retry).crop((130, 28, 160, 57)), (336, 28))
            return picture
        normal = image("right shift", "enter")
        fragment = fixture.covered_skip_word(normal, words)
        self.assertTrue(fixture.matches_keycap(normal, fragment, "Skip"))
        self.assertFalse(fixture.matches_keycap(image("left shift", "enter"), fragment, "Skip"))
        self.assertIsNone(fixture.covered_skip_word(image("right shift", "blank"), words))
        for changed in (words[:-1], [dict(words[0], text="POINT")] + words[1:],
                        [dict(words[0], y=18)] + words[1:], words + words):
            self.assertIsNone(fixture.covered_skip_word(normal, changed))

    def test_guarded_keypress_releases_the_same_key_and_never_clicks(self):
        for case in ("retry", "skip", "initially background", "changed offer", "focus lost", "focus lost in capture",
                     "viewport moved in OCR", "wrong captured size", "held", "remapped", "deadline",
                     "overlay clears", "overlay persists", "overlay then remap", "overlay offer changes",
                     "overlay loses focus", "overlay user moves", "overlay deadline", "overlay older bridge"):
            with self.subTest(case=case), TemporaryDirectory() as output:
                action = "Retry" if case == "retry" else "Skip"
                vk, scan = (0x0D, 0x1C) if action == "Retry" else (0xA1, 0x36)
                window = Mock(last_method="dxgi")
                window.find.return_value = 81
                image = self.menu("left shift" if case in ("remapped", "overlay then remap") else
                                  "enter" if action == "Retry" else "right shift")
                window.foreground_dxgi.return_value = image if case != "wrong captured size" else image.crop((0, 0, 200, 100))
                u = window.user32
                elapsed = 0
                ocr_ran = False
                def sleep(duration):
                    nonlocal elapsed
                    elapsed += duration
                events = []
                cursor = [(105, 95)]
                def foreground():
                    if case == "focus lost in capture" and window.foreground_dxgi.called:
                        return 92
                    if case == "initially background" and not window.raise_window.called:
                        return 92
                    if case == "overlay loses focus" and elapsed >= .35:
                        return 92
                    return 92 if case == "focus lost" and events and elapsed > .1 else 81
                u.GetForegroundWindow.side_effect = foreground
                def cursor_position(out):
                    out._obj.x, out._obj.y = cursor[0]
                    return 1
                def move(x, y):
                    cursor[0] = (x, y)
                    return 1
                u.GetCursorPos.side_effect = cursor_position
                u.SetCursorPos.side_effect = move
                u.GetWindowThreadProcessId.side_effect = lambda hwnd, out: setattr(out._obj, "value", 45)
                def rect(hwnd, out):
                    out._obj.right, out._obj.bottom = image.size
                    return 1
                u.GetClientRect.side_effect = rect
                def client_origin(hwnd, pt):
                    pt._obj.x = 10 if case == "viewport moved in OCR" and ocr_ran else 0
                    return 1
                u.ClientToScreen.side_effect = client_origin
                u.MapVirtualKeyW.return_value = scan
                u.GetAsyncKeyState.return_value = 0x8000 if case == "held" else 0
                u.keybd_event.side_effect = lambda *args: events.append((args, elapsed))
                def verify_offer():
                    if case == "changed offer" or (case == "overlay offer changes" and elapsed >= .35):
                        raise RuntimeError("changed offer")
                verify = Mock(side_effect=verify_offer)
                covered = (Mock(side_effect=fixture.ReplaySkipUnavailable("old bridge"))
                           if case == "overlay older bridge" else None)
                def ocr(*args, **kwargs):
                    nonlocal ocr_ran
                    ocr_ran = True
                    if case.startswith("overlay") and (window.foreground_dxgi.call_count == 1 or case == "overlay persists"):
                        return json.dumps([dict(self.words(action)[1], text="HECKPOINT")])
                    if case == "overlay user moves":
                        cursor[0] = (87, 52)
                    return json.dumps(self.words(action))
                with (patch.dict(sys.modules, winshot=window), patch.object(fixture.time, "monotonic", lambda: elapsed),
                      patch.object(fixture.shutil, "which", return_value=None),
                      patch.object(fixture.time, "sleep", sleep), patch.object(fixture.subprocess, "CREATE_NO_WINDOW", 0, create=True),
                      patch.object(fixture, "covered_skip_word", return_value=self.words(action)[1]),
                      patch.object(fixture.subprocess, "check_output", side_effect=ocr)):
                    errors = {"changed offer": "changed offer", "focus lost": "focus", "held": "held",
                              "focus lost in capture": "focus", "viewport moved in OCR": "viewport", "wrong captured size": "viewport",
                              "remapped": "keycap", "deadline": "time", "overlay persists": "label",
                              "overlay then remap": "keycap", "overlay offer changes": "changed offer",
                              "overlay loses focus": "focus", "overlay deadline": "deadline"}
                    if case in errors:
                        with self.assertRaisesRegex(RuntimeError, errors[case]):
                            limit = .15 if case == "overlay deadline" else 1 if case == "deadline" else 20
                            fixture.press_button(action, Path(output), 1, verify, limit)
                    else:
                        fixture.press_button(action, Path(output), 1, verify, 20, verify_covered_skip=covered)
                if covered is not None:
                    covered.assert_called_once_with()
                if case == "initially background":
                    window.raise_window.assert_called_once_with(81)
                    u.SetForegroundWindow.assert_called_once_with(92)
                if case in ("retry", "skip", "initially background", "focus lost", "overlay clears", "overlay user moves", "overlay older bridge"):
                    self.assertEqual([args for args, _ in events], [(vk, scan, 0, 0), (vk, scan, 2, 0)])
                    if case != "focus lost":
                        self.assertGreaterEqual(events[1][1] - events[0][1], 1.6)
                else:
                    self.assertEqual(events, [])
                u.mouse_event.assert_not_called()
                window.capture.assert_not_called()
                if case in ("focus lost in capture", "wrong captured size"):
                    self.assertFalse(ocr_ran)
                if case.startswith("overlay"):
                    self.assertTrue(u.SetCursorPos.called)
                    parked = u.SetCursorPos.call_args_list[0].args
                    self.assertLess(parked[1], image.height // 2)
                    if case == "overlay user moves":
                        self.assertEqual(cursor[0], (87, 52))
                    elif case == "overlay loses focus":
                        self.assertEqual(cursor[0], parked)
                    else:
                        self.assertEqual(cursor[0], (105, 95))
                    if case in ("overlay offer changes", "overlay loses focus", "overlay deadline"):
                        self.assertEqual(window.foreground_dxgi.call_count, 1)
                    if case == "overlay persists":
                        self.assertLessEqual(window.foreground_dxgi.call_count, 6)
                    if case == "overlay then remap":
                        self.assertEqual(window.foreground_dxgi.call_count, 2)
                else:
                    self.assertEqual(window.foreground_dxgi.call_count, 1)
                    u.SetCursorPos.assert_not_called()


if __name__ == "__main__":
    unittest.main()
