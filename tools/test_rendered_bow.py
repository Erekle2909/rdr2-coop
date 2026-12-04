import unittest
from unittest.mock import Mock

import rendered_bow_check as bow


class RenderedBowTest(unittest.TestCase):
    def simulate(self, fault=None):
        elapsed = 0.0
        ammo, shots = 8, 255
        attack = aim = False
        near_ground = False
        events, history = [], []

        def sleep(seconds):
            nonlocal elapsed
            elapsed += seconds

        def sample():
            native = dict(process=51, ped=99, thread=71, record=5, party=3, host=1, guest=2,
                          ready=True, weapon=bow.BOW, regularArrows=True, ammo=ammo, aiming=aim, attack=attack,
                          ground=near_ground, pitch=-30 if near_ground else 0)
            peer = dict(player=1, id=2, playerSeq=round(elapsed*20)+1, playerTimeMs=round(elapsed*1000),
                        playerStateAgeMs=40, playerWeapon=bow.BOW, playerShots=shots, playerAiming=aim)
            if fault == "ammo early" and attack:
                native["ammo"] -= 1
            if fault == "shot early" and attack:
                peer["playerShots"] = 0
            if fault == "stale" and attack:
                peer["playerStateAgeMs"] = 2600
            if fault == "wrong host" and attack:
                peer["player"] = 3
            if fault == "changed party" and attack:
                native["party"] += 1
            if fault == "frozen clock":
                peer.update(playerTimeMs=0, playerSeq=1)
            if fault == "wrong stage":
                native["ready"] = False
            if fault == "wrong ammo":
                native["regularArrows"] = False
            if fault == "focus" and attack:
                raise RuntimeError("focus lost")
            return native, peer

        def mouse(event):
            nonlocal aim, attack, near_ground, ammo, shots
            events.append(event)
            if event == "aim down": aim = True
            if event == "aim up": aim = False
            if event == "look down": near_ground = fault != "obstructed"
            if event == "draw down": attack = True
            if event == "draw up":
                if aim:
                    if fault != "no arrow": ammo -= 1
                    shots = (shots + (2 if fault == "double" else 1)) % 256
                attack = False
        try:
            result = bow.trial(sample, mouse, lambda: elapsed, sleep, lambda phase, native, peer: history.append(phase))
            return result, events, history
        finally:
            self.assertFalse(attack or aim, "all acquired buttons released")
            if fault in ("wrong stage", "wrong ammo"):
                self.assertEqual(events, [])
            if fault == "obstructed":
                self.assertNotIn("draw down", events)
            if fault in ("ammo early", "shot early", "stale", "focus"):
                self.assertLess(events.index("aim up"), events.index("draw up"))

    def test_native_draw_and_one_arrow_match_the_remote_wrapped_counter(self):
        result, events, phases = self.simulate()
        self.assertGreaterEqual(result["heldMs"], 5000)
        self.assertEqual((result["shotsBefore"], result["shotsAfter"], result["arrowsBefore"], result["arrowsAfter"]), (255, 0, 8, 7))
        self.assertEqual(events.count("draw down"), 1)
        self.assertIn("draw", phases)

    def test_wrong_context_obstruction_and_missing_or_extra_evidence_fail(self):
        for fault in ("wrong stage", "wrong ammo", "obstructed", "ammo early", "shot early", "stale",
                      "focus", "wrong host", "changed party", "frozen clock", "no arrow", "double"):
            with self.subTest(fault=fault), self.assertRaises(RuntimeError):
                self.simulate(fault)

    def test_mouse_rejects_existing_input_or_a_foreground_pid_change_and_can_release(self):
        api = Mock()
        pid = 51
        api.GetForegroundWindow.return_value = 222
        api.GetWindowThreadProcessId.side_effect = lambda hwnd, out: setattr(out._obj, "value", pid)
        api.GetAsyncKeyState.return_value = 0x8000
        with self.assertRaisesRegex(RuntimeError, "already held"):
            bow.GameMouse(api, 222, 51)
        api.GetAsyncKeyState.return_value = 0
        mouse = bow.GameMouse(api, 222, 51)
        mouse.send("aim down")
        mouse.send("draw down")
        pid = 66
        with self.assertRaisesRegex(RuntimeError, "foreground"):
            mouse.send("draw up")
        mouse.send("aim up")
        mouse.send("draw up")
        self.assertEqual([c.args[0] for c in api.mouse_event.call_args_list], [8, 2, 16, 4])

    def test_replay_required_for_physical_input(self):
        import guest_stow_check
        from contextlib import redirect_stderr
        from io import StringIO
        with self.assertRaises(SystemExit), redirect_stderr(StringIO()):
            guest_stow_check.parse_args(["--check-rendered-bow"])
        self.assertTrue(guest_stow_check.parse_args(["--replay", "--check-rendered-bow"]).check_rendered_bow)


if __name__ == "__main__":
    unittest.main()
