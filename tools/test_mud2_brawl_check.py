import unittest
from pathlib import Path
from unittest.mock import Mock, patch

import mud2_brawl_check as brawl
from mud2_brawl_check import crossed


class GuestPunchEvidence(unittest.TestCase):
    def setUp(self):
        self.start = dict(thread=21, actor=25631, worldId=15, stage=1, crossings=2)
        self.hit = dict(guest=4, sequence=45, stage=1, before=60, after=50)
        self.state = dict(self.start, stage=3, crossings=3, lastPunch=self.hit, dead=False)

    def test_native_progression_after_own_hit(self):
        self.assertTrue(crossed(self.start, self.state, 4, {45}))
        self.start["stage"] = self.hit["stage"] = 6
        self.assertFalse(crossed(self.start, self.state, 4, {45}))
        self.assertTrue(crossed(self.start, dict(self.state, stage=7), 4, {45}))

    def test_no_credit_for_host_punch_replay_or_dead_actor(self):
        for changes in [dict(stage=1), dict(crossings=2), dict(thread=22), dict(actor=25632),
                        dict(worldId=16), dict(dead=True), dict(lastPunch=None)]:
            with self.subTest(changes=changes):
                self.assertFalse(crossed(self.start, dict(self.state, **changes), 4, {45}))
        for changes in [dict(guest=3), dict(sequence=44), dict(stage=6), dict(before=50), dict(after=0), dict(after=70)]:
            with self.subTest(changes=changes):
                state = dict(self.state, lastPunch=dict(self.hit, **changes))
                self.assertFalse(crossed(self.start, state, 4, {45}))


class NativeReplaySetup(unittest.TestCase):
    def drive(self, frames):
        frame = None
        def get(method, path):
            nonlocal frame
            self.assertEqual(method, "GET")
            if path == "/state":
                frame = next(frames)
                name, cp, cinematic = frame
                return dict(mission=dict(running=name, checkpoint=cp), player=dict(control=True, dead=False, down=False),
                            screen=dict(cutscene=cinematic, fadingOut=False, fadedOut=False, loading=False))
            self.assertEqual(path, "/mission/story")
            return dict(running=frame[0], failScreen=False)
        with (patch.object(brawl, "call", side_effect=get),
              patch.object(brawl, "skip_offered_checkpoint") as skip, patch.object(brawl.time, "sleep")):
            limit = brawl.time.monotonic() + 10
            bot, record, out = Mock(), Mock(), Path(".")
            brawl.stage_replay(bot, out, limit, record)
            return [(c.args[2:4], c.kwargs["deadline"] == limit) for c in skip.call_args_list]

    def test_recorded_checkpoint_order_hands_off_at_two(self):
        # 192219 replay: intro through 52.4 s, CP1 at 97.8, MUD2_MCS_1 at 132, CP2 at 139.3.
        frames = [(None, -1, True), ("mudtown2", 0, True), ("mudtown2", 0, False),
                  ("mudtown2", 1, False), ("mudtown2", 1, True), ("mudtown2", 2, False)]
        self.assertEqual(self.drive(iter(frames)), [((0, 1), True), ((1, 2), True)])

    def test_never_skips_two_or_an_unexpected_mission(self):
        self.assertEqual(self.drive(iter([("mudtown2", 2, True), ("mudtown2", 2, False)])), [])
        self.assertEqual(self.drive(iter([("mudtown2", 1, False), ("mudtown2", 2, False)])), [((1, 2), True)])
        for frame in [("mudtown2", 25, False), ("hunting1", 0, False)]:
            with self.subTest(frame=frame), self.assertRaises(RuntimeError):
                self.drive(iter([frame]))

    def test_owned_replay_failure_runs_cleanup_after_guest_leaves(self):
        bot = Mock()
        bot.wait_for.return_value = {"id": 2, "host": 1}
        order = []
        bot.quit.side_effect = lambda: order.append("guest left")
        def request(method, path, params=None):
            if path == "/net":
                return dict(myId=1, hostId=1)
            return dict(running="mudtown2")
        import tempfile
        with (tempfile.TemporaryDirectory() as temp, patch.object(brawl.bridge, "REPO", temp),
              patch.object(brawl.bridge, "call", return_value={"ok": True}), patch.object(brawl, "call", side_effect=request),
              patch.object(brawl, "prepare_replay", return_value=(46, 1)), patch.object(brawl, "Bot", return_value=bot),
              patch.object(brawl, "stage_replay", side_effect=RuntimeError("no native offer")),
              patch.object(brawl, "stop_replay", side_effect=lambda n, m: order.append((n, m))),
              patch("sys.argv", ["test", "--replay"]), patch("builtins.print")):
            self.assertEqual(brawl.main(), 1)
            self.assertEqual(order, ["guest left", (46, "mudtown2")])
            log = next(Path(temp).rglob("result.json"))
            self.assertIn('"returnedToStory": true', log.read_text(encoding="utf-8"))


if __name__ == "__main__":
    unittest.main()
