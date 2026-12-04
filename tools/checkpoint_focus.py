"""Temporarily compose the game for an HWND-only checkpoint capture."""
import ctypes
from ctypes import wintypes as wt
import os
import time


class _LastInput(ctypes.Structure):
    _fields_ = [("size", wt.UINT), ("tick", wt.DWORD)]


class ToolWindow:
    def __init__(self, u, game, bounds):
        self.u, self.game = u, game
        self.foreign = False
        self.hook = self.hwnd = None
        u.CreateWindowExW.argtypes = [wt.DWORD, wt.LPCWSTR, wt.LPCWSTR, wt.DWORD, ctypes.c_int, ctypes.c_int,
                                      ctypes.c_int, ctypes.c_int, wt.HWND, wt.HMENU, wt.HINSTANCE, ctypes.c_void_p]
        u.CreateWindowExW.restype = wt.HWND
        u.SetLayeredWindowAttributes.argtypes = [wt.HWND, wt.DWORD, wt.BYTE, wt.DWORD]
        u.DestroyWindow.argtypes = [wt.HWND]
        u.GetLastInputInfo.argtypes = [ctypes.POINTER(_LastInput)]
        u.GetWindowThreadProcessId.argtypes = [wt.HWND, ctypes.POINTER(wt.DWORD)]
        u.PeekMessageW.argtypes = [ctypes.POINTER(wt.MSG), wt.HWND, wt.UINT, wt.UINT, wt.UINT]
        u.DispatchMessageW.argtypes = [ctypes.POINTER(wt.MSG)]
        callback_type = ctypes.WINFUNCTYPE(None, wt.HANDLE, wt.DWORD, wt.HWND, wt.LONG, wt.LONG, wt.DWORD, wt.DWORD)
        u.SetWinEventHook.argtypes = [wt.DWORD, wt.DWORD, wt.HMODULE, callback_type, wt.DWORD, wt.DWORD, wt.DWORD]
        u.SetWinEventHook.restype = wt.HANDLE
        u.UnhookWinEvent.argtypes = [wt.HANDLE]
        self.callback = callback_type(self._foreground_event)
        self.input_tick = self._last_input()
        try:
            # Built-in STATIC class, hidden WS_POPUP, layered tool window. Showing it later
            # with SW_SHOWNOACTIVATE is separate from the guarded foreground transfer.
            self.hwnd = u.CreateWindowExW(0x80000 | 0x80 | 0x20, "STATIC", "", 0x80000000,
                                          bounds[0] + 1, bounds[1] + 1, 1, 1, None, None, None, None)
            pid = wt.DWORD()
            if (not self.hwnd or not u.GetWindowThreadProcessId(self.hwnd, ctypes.byref(pid))
                    or pid.value != os.getpid() or not u.SetLayeredWindowAttributes(self.hwnd, 0, 1, 2)):
                raise RuntimeError("Cannot identify the checkpoint capture helper window")
            self.hook = u.SetWinEventHook(3, 3, None, self.callback, 0, 0, 0)  # EVENT_SYSTEM_FOREGROUND
            if not self.hook:
                raise RuntimeError("Cannot observe foreground changes during checkpoint capture")
        except BaseException:
            self.close()
            raise

    def _foreground_event(self, hook, event, hwnd, obj, child, thread, tick):
        if hwnd not in (self.hwnd, self.game):
            self.foreign = True

    def _last_input(self):
        stamp = _LastInput(ctypes.sizeof(_LastInput), 0)
        if not self.u.GetLastInputInfo(ctypes.byref(stamp)):
            raise RuntimeError("Cannot verify the last user input during checkpoint capture")
        return stamp.tick

    def unchanged(self):
        msg = wt.MSG()
        while self.u.PeekMessageW(ctypes.byref(msg), None, 0, 0, 1):
            self.u.DispatchMessageW(ctypes.byref(msg))
        return not self.foreign and self._last_input() == self.input_tick

    def close(self):
        if self.hook:
            self.u.UnhookWinEvent(self.hook)
        if self.hwnd:
            self.u.DestroyWindow(self.hwnd)


def capture_while_composed(u, game, bounds, deadline, same_process, verify_offer, capture):
    """Only the owned helper may receive foreground, and only the game may supply pixels."""
    verify_offer()
    if not same_process() or u.GetForegroundWindow() != game:
        raise RuntimeError("Game focus or process changed before checkpoint capture")
    helper = ToolWindow(u, game, bounds)

    def guard(expected):
        if (time.monotonic() >= deadline or not same_process() or not helper.unchanged()
                or u.GetForegroundWindow() != expected):
            raise RuntimeError("Foreground, input, process or deadline changed during checkpoint capture")

    def activate(origin, target):
        if not u.SetForegroundWindow(target):
            raise RuntimeError("Windows refused the checkpoint capture foreground transfer")
        # Cross-thread activation can complete on a later dispatch.
        until = time.monotonic() + .35
        while u.GetForegroundWindow() != target:
            if (time.monotonic() >= until or not same_process() or not helper.unchanged()
                    or u.GetForegroundWindow() not in (origin, target)):
                raise RuntimeError("Checkpoint capture foreground transfer was interrupted")
            time.sleep(.01)

    try:
        guard(game)
        u.ShowWindow(helper.hwnd, 4)  # SW_SHOWNOACTIVATE
        guard(game)
        try:
            activate(game, helper.hwnd)
            guard(helper.hwnd)
            image = capture(lambda: guard(helper.hwnd))
        finally:
            # If a person or another app took over, leave their foreground alone.
            if same_process() and helper.unchanged() and u.GetForegroundWindow() == helper.hwnd:
                activate(helper.hwnd, game)
        guard(game)
        verify_offer()
        guard(game)
        return image
    finally:
        helper.close()
