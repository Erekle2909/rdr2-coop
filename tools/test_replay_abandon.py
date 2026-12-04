import time
import unittest
from unittest.mock import Mock, patch

from PIL import Image, ImageDraw

import replay_abandon as a


RECEIPT = dict(ok=True, replaying="hunting1", record=18, requestId="bd" * 16)
BOUND = a.Reservation.from_receipt(RECEIPT, 321, 1, 42)


class ReplayState(unittest.TestCase):
    def setUp(self):
        self.story = dict(finished=42, running="hunting1", failScreen=False,
                          replay=dict(name="hunting1", record=18, requestId=BOUND.request_id,
                                      state="running", error=None, launcherRunning=False))
        self.state = dict(session=dict(role="host", hostId=1, myId=1, players=1, partyMembers=[], partyId=0),
                          mission=dict(running="hunting1"), player=dict(health=500, dead=False, down=False, visible=True, control=True),
                          screen=dict(loading=False, cutscene=False, fadingOut=False, fadedOut=False, fadingIn=False))
        self.stage = dict(processId=321, stageFlags=32768, stageRecord=18, gameMode=-1, pauseMenu=False)
        self.log, self.fail = 0, [2, 0, 18] + [0] * 9

    def get(self, method, path, deadline, params=None):
        self.assertEqual(method, "GET")
        if path == "/global":
            if params["index"] == 1898068:
                return {"ints": [self.log]}
            self.assertEqual(params, {"index": 1347343, "count": 12})
            return {"ints": self.fail}
        return {"/mission/story": self.story, "/state": self.state, "/mission/mud3-handoff": self.stage}[path]

    def read(self):
        with patch.object(a, "_request", self.get):
            return a._read(BOUND, None)[0]

    def test_real_replay_and_log_flag(self):
        self.assertEqual(self.read(), "playing")
        self.log = 1
        self.assertEqual(self.read(), "log")
        self.stage["stageFlags"] = 0
        self.assertEqual(self.read(), "transition")

    def test_sticky_feed_source_record_and_cancel_flags(self):
        self.story.update(running=None, failScreen=True, failRecord=18, failChoices={"message": 451})
        self.state["mission"]["running"] = None
        self.assertEqual(self.read(), "fail")
        for flags in (2, 4, 32, 64):
            self.fail[-1] = flags
            self.assertEqual(self.read(), "transition")
        self.fail[-1], self.fail[0] = 0, 1
        self.assertEqual(self.read(), "transition")
        self.story["failRecord"] = 17
        with self.assertRaisesRegex(RuntimeError, "different stage"):
            self.read()

    def test_return_requires_cleared_native_replay_and_living_control(self):
        self.state["mission"]["running"], self.story["running"] = None, None
        self.assertEqual(self.read(), "transition")
        self.stage["stageFlags"] = 0
        self.assertEqual(self.read(), "returned")
        self.story["replay"]["launcherRunning"] = True
        self.assertEqual(self.read(), "transition")
        self.story["replay"]["launcherRunning"] = False
        self.state["player"]["control"] = False
        self.assertEqual(self.read(), "transition")

    def test_replacement_host_party_receipt_or_count_stops(self):
        for obj, key, val in ((self.stage, "processId", 222), (self.state["session"], "players", 2),
                              (self.state["session"], "hostId", 3), (self.story, "finished", 43),
                              (self.story["replay"], "requestId", "ce"*16), (self.story["replay"], "name", "mudtown3")):
            old, obj[key] = obj[key], val
            with self.subTest(key=key), self.assertRaises(RuntimeError):
                self.read()
            obj[key] = old

    def test_unrelated_launch_receipt_rejected(self):
        for change in (dict(record=14), dict(requestId=""), dict(ok=False), dict(replaying="mudtown3"), dict(requestId=None)):
            with self.subTest(change=change), self.assertRaises(ValueError):
                a.Reservation.from_receipt({**RECEIPT, **change}, 321, 1, 42)


def word(text, x, y, width):
    return dict(text=text, x=x, y=y, width=width, height=18)


def draw_back(draw, x, y, brightness=255):
    draw.rectangle((x, y, x+43, y+28), fill=brightness)
    for row, (lo, hi) in enumerate(((5,5),(4,5),(2,5),(0,33),(1,33),(2,5),(4,5))):
        draw.line((x+5+lo, y+11+row, x+5+hi, y+11+row), fill=0)


class MenuProof(unittest.TestCase):
    def setUp(self):
        self.image = Image.new("L", (620, 300))
        self.draw = ImageDraw.Draw(self.image)
        self.words = [word("Log", 20, 20, 29)]
        x = 20
        for part in BOUND.title.split():
            self.words.append(word(part, x, 68, len(part)*9))
            x += len(part)*9+5
        self.words.extend([word("Abandon", 315, 251, 63), word("Mission", 386, 251, 63)])
        self.draw.text((387, 252), "Mission", fill=255)
        draw_back(self.draw, 459, 245)

    def key(self):
        return a.menu_key(self.image, self.words, "log", BOUND.title)

    def test_exact_log_title_and_positive_keycap(self):
        self.assertEqual(self.key(), 8)
        for i in (0, 2, -2):
            saved = self.words[i]["text"]
            self.words[i]["text"] = "Other"
            self.assertIsNone(self.key())
            self.words[i]["text"] = saved
        self.words.extend(self.words[1:7])
        self.assertIsNone(self.key())

    def test_unknown_dark_and_displaced_keys_leave_menu(self):
        self.draw.rectangle((459,245,503,275), fill=0)
        draw_back(self.draw, 529, 245)
        self.assertIsNone(self.key())
        draw_back(self.draw, 459, 245, 100)
        self.assertIsNone(self.key())
        self.draw.rectangle((459,245,503,275), fill=255)
        self.draw.text((474, 250), "F", fill=0)
        self.assertIsNone(self.key())

    def test_cancel_must_have_both_native_buttons(self):
        self.words[-2] = word("Cancel",315,251,63)
        self.assertIsNone(a.menu_key(self.image, self.words, "fail", BOUND.title))
        self.words = [word("Retry", 42, 251, 43), word("Checkpoint", 92, 251, 92)] + self.words[-2:]
        x, y = 194, 245
        self.draw.rectangle((x, y, x+29, y+28), fill=255)
        self.draw.rectangle((x+24, y+8, x+25, y+19), fill=0)
        self.draw.rectangle((x+6, y+18, x+25, y+19), fill=0)
        self.draw.polygon([(x+5,y+18),(x+10,y+14),(x+10,y+21)], fill=0)
        self.assertEqual(a.menu_key(self.image, self.words, "fail", BOUND.title), 0x08)

    def test_missing_label_on_second_frame_prevents_input(self):
        from pathlib import Path
        winshot, focused = Mock(), Mock()
        frames = [(self.image, Path("first.png"), self.words), (self.image, Path("second.png"), [])]
        with patch.object(a, "_window", return_value=(winshot, 123, focused)), \
             patch.object(a.ui, "client_bounds", return_value=(0,0,620,300)), \
             patch.object(a.ui, "read_button", autospec=True, side_effect=frames) as capture:
            with self.assertRaisesRegex(RuntimeError, "second.png"):
                a._press_visible(BOUND, ".", "log", Mock(), time.monotonic()+20)
        self.assertEqual(capture.call_count, 2)
        winshot.user32.keybd_event.assert_not_called()


class NativeCleanup(unittest.TestCase):
    def flow(self, phases, on_press=None):
        self.posts, self.presses = [], []
        def read(*args):
            phase = next(stream)
            return (phase, 452 if phase == "fail" else 0, 150, 0) if isinstance(phase, str) else phase
        def press(bound, out, name, verify, deadline):
            verify()
            if on_press:
                on_press(name)
            self.presses.append(name)
            return name + ".png"
        def wait(check, *_):
            result = check()
            if not result:
                raise RuntimeError("native gate unavailable")
            return result
        stream = iter(phases)
        with patch.object(a, "_read", read), patch.object(a, "_press_visible", press), \
             patch.object(a, "_window", return_value=(None,None,Mock())), patch.object(a.ui, "wait", wait), \
             patch.object(a, "_request", side_effect=lambda *args:self.posts.append(args)) , patch.object(a.time, "sleep"):
            return a.abandon_replay(RECEIPT, 321, 1, 42, ".", time.monotonic()+60)

    def test_open_once_and_verify_both_offers_and_return(self):
        result = self.flow(["playing", "playing", "log", "log", "fail", "fail", "returned", "returned"])
        self.assertEqual([p[1] for p in self.posts], ["/act/prompt"])
        self.assertEqual(self.posts[0][3], {"control":"INPUT_PLAYER_MENU","group":2,"ms":120})
        self.assertEqual(self.presses, ["log","fail"])
        self.assertTrue(result["returnedToStory"])

    def test_existing_fail_skips_log(self):
        self.flow(["fail", "fail", "returned", "returned"])
        self.assertEqual(self.posts, [])
        self.assertEqual(self.presses, ["fail"])

    def test_natural_return_requires_two_samples_and_no_input(self):
        self.assertTrue(self.flow(["transition", "returned", "returned"])["alreadyReturned"])
        self.assertEqual(self.posts, [])
        self.assertEqual(self.presses, [])
        with self.assertRaisesRegex(RuntimeError, "did not persist"):
            self.flow(["returned", "playing"])

    def test_log_closing_is_not_native_acknowledgement(self):
        with self.assertRaises(RuntimeError):
            self.flow(["log", "log", "playing"])
        self.assertEqual(self.presses, ["log"])

    def test_replaced_offer_and_health_drop_stop(self):
        for sample in (("fail", 453, 150, 0), ("fail", 452, 149, 0), ("fail", 452, 150, 1)):
            with self.subTest(sample=sample), self.assertRaises(RuntimeError):
                self.flow(["fail", sample])
            self.assertEqual(self.posts, [])
            self.assertEqual(self.presses, [])
