import unittest
import sys
from unittest.mock import Mock, patch

import mud3_scene_check as check


class SpawnPreflightTest(unittest.TestCase):
    site = (0., 0., 0.)

    def run_preflight(self, first, later=None, players=1, distance=35, offered=True, later_distance=None):
        self.nudged = False
        self.move = Mock(side_effect=lambda pid: setattr(self, "nudged", True))
        def get(method, path):
            self.assertEqual(method, "GET")
            if path == "/mission/mud3-handoff":
                blocked, flag = (later or first) if self.nudged else first
                return dict(processId=42, pauseMenu=False, respawnRunning=blocked, stageFlags=flag, gameMode=-1,
                            mainRunning=False, flowState=1, candidateCount=3, candidateFlags=5, introRunning=True, introState=3)
            if path == "/mission/list":
                return {"offered": [{"name": "mudtown3", "at": self.site}] if offered else []}
            if path == "/mission/story":
                return dict(running=None, failScreen=False)
            if path == "/state":
                x = later_distance if self.nudged and later_distance is not None else distance
                return dict(session=dict(role="host", players=players), player=dict(pos=(x, 0, 0), control=True,
                            visible=True, dead=False, down=False), screen=dict(cutscene=False, loading=False, fadedOut=False))
            self.fail(path)
        with patch.object(check, "call", side_effect=get), patch.object(check, "walk_focused_game", self.move):
            check.clear_marker_spawn(self.site, Mock())

    def test_clear_gate_leaves_keyboard_alone(self):
        self.run_preflight((False, 0))
        self.move.assert_not_called()

    def test_positive_spawn_gate_steps_once_and_checks_native_release(self):
        self.run_preflight((True, 4096), (False, 0))
        self.move.assert_called_once_with(42)

    def test_partial_gate_no_invitation_or_other_players_never_issue_input(self):
        for first, kwargs in [((False, 4096), {}), ((True, 4096), {"players": 2}),
                              ((True, 4096), {"offered": False}), ((True, 4096), {"distance": 30})]:
            with self.subTest(first=first, kwargs=kwargs), self.assertRaises(RuntimeError):
                self.run_preflight(first, **kwargs)
            self.move.assert_not_called()

    def test_crossing_rendezvous_limit_aborts_before_guests_join(self):
        with self.assertRaises(RuntimeError):
            self.run_preflight((True, 4096), (False, 0), later_distance=29)
        self.move.assert_called_once_with(42)


class SpawnWindowTest(unittest.TestCase):
    def test_input_requires_matching_process_and_foreground_window(self):
        for actual_pid, focused in [(41, 71), (42, 72)]:
            window = Mock()
            window.find.return_value = 71
            u = window.user32
            u.GetForegroundWindow.return_value = focused
            u.GetWindowThreadProcessId.side_effect = lambda hwnd, pid: setattr(pid._obj, "value", actual_pid)
            with self.subTest(pid=actual_pid, focus=focused), patch.dict(sys.modules, winshot=window), self.assertRaises(RuntimeError):
                check.walk_focused_game(42)
            u.keybd_event.assert_not_called()
            window.raise_window.assert_not_called()

    def test_mid_step_focus_loss_releases_the_key(self):
        window = Mock()
        window.find.return_value = 71
        u = window.user32
        u.GetForegroundWindow.side_effect = [71, 72]
        u.GetAsyncKeyState.return_value = 0
        u.MapVirtualKeyW.return_value = 17
        u.GetWindowThreadProcessId.side_effect = lambda hwnd, pid: setattr(pid._obj, "value", 42)
        with patch.dict(sys.modules, winshot=window), self.assertRaises(RuntimeError):
            check.walk_focused_game(42)
        self.assertEqual([entry.args for entry in u.keybd_event.call_args_list], [(87, 17, 0, 0), (87, 17, 2, 0)])
