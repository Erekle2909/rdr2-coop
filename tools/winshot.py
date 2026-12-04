"""Screenshot of the RDR2 window for in-game checks.

With dxcam installed (pip install dxcam) the frame comes from Desktop Duplication on the
game's monitor, with focus handed for ~0.3 s to a tiny helper window: a focused borderless
DX12/Vulkan game runs in independent flip, which neither duplication nor GDI can read.
pauseOnFocusLoss must be off. Without dxcam the game is raised and the screen read by GDI,
which can return a stale frame.

    python tools/winshot.py out.png [--scale 0.5]
    python tools/winshot.py dir/ --every 2 --count 10     # a numbered series
"""
import argparse
import ctypes
import ctypes.wintypes as wt
import os
import sys
import time

from PIL import Image, ImageGrab

user32 = ctypes.WinDLL("user32", use_last_error=True)
user32.SetProcessDpiAwarenessContext.argtypes = [ctypes.c_void_p]
user32.FindWindowW.restype = wt.HWND
user32.GetForegroundWindow.restype = wt.HWND
user32.GetWindowRect.argtypes = [wt.HWND, ctypes.POINTER(wt.RECT)]
user32.SetForegroundWindow.argtypes = [wt.HWND]
user32.ShowWindow.argtypes = [wt.HWND, ctypes.c_int]
user32.IsIconic.argtypes = [wt.HWND]
user32.GetParent.restype = wt.HWND
user32.GetParent.argtypes = [wt.HWND]


def find(title):
    user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))  # per-monitor v2: real pixel sizes
    hwnd = user32.FindWindowW(None, title)
    if not hwnd:
        raise SystemExit(f"no window titled {title!r}")
    return hwnd


def raise_window(hwnd):
    if user32.IsIconic(hwnd):
        user32.ShowWindow(hwnd, 9)  # SW_RESTORE
    # Windows only lets the process with the last input change the foreground; a synthetic Alt tap counts.
    user32.keybd_event(0x12, 0, 0, 0)
    user32.keybd_event(0x12, 0, 2, 0)
    user32.SetForegroundWindow(hwnd)


_cams = {}               # dxcam camera per monitor
last_foreground = None   # whether the game was in front for the last capture
last_method = None       # "dxgi" (a live frame) or "gdi" (may be the last frame the compositor saw)

user32.MonitorFromWindow.restype = ctypes.c_void_p
user32.MonitorFromWindow.argtypes = [wt.HWND, wt.DWORD]


def _dxcam_available():
    try:
        import dxcam  # noqa: F401
        return True
    except ImportError:
        return False


def _dxgi_grab(hwnd, rect, *, exact_output=False):
    """Desktop Duplication (pip install dxcam) on the monitor the game is on. While the game has focus Windows
    shows it in independent flip, past the compositor: duplication then only reports access lost and GDI gets
    a stale frame. capture() therefore hands focus to a tiny helper window for the grab. None when dxcam is
    missing or has no new frame."""
    try:
        import dxcam
    except ImportError:
        if exact_output:
            raise RuntimeError("dxcam could not be imported")
        return None
    try:
        mon = user32.MonitorFromWindow(hwnd, 2)   # MONITOR_DEFAULTTONEAREST
        outputs = vars(dxcam)["__factory"].outputs[0]
        idx = next((i for i, o in enumerate(outputs) if mon and int(o.hmonitor or 0) == int(mon)), None)
        if idx is None:
            if exact_output:
                raise RuntimeError("dxcam could not identify the game monitor")
            idx = 0
        cam = _cams.get(idx)
        if cam is None:
            cam = _cams[idx] = dxcam.create(output_idx=idx, output_color="RGB")
        if exact_output and cam.is_capturing:
            raise RuntimeError("dxcam is already streaming buffered frames")
        desk = outputs[idx].desc.DesktopCoordinates
        w, h = cam.width, cam.height
        left = min(max(0, rect.left - desk.left), w - 1)
        top = min(max(0, rect.top - desk.top), h - 1)
        right = min(max(left + 1, rect.right - desk.left), w)
        bottom = min(max(top + 1, rect.bottom - desk.top), h)
        frame = None
        for _ in range(20):
            frame = cam.grab(region=(left, top, right, bottom))
            if frame is not None:
                break
            time.sleep(0.03)
        return Image.fromarray(frame) if frame is not None else None
    except Exception as exc:  # ordinary screenshots can still fall back to GDI
        if exact_output:
            raise RuntimeError(f"{type(exc).__name__}: {exc}") from exc
        return None


def foreground_dxgi(hwnd, bounds):
    """Grab new pixels on the window's own monitor without changing foreground or using GDI."""
    if user32.GetForegroundWindow() != hwnd:
        return None
    image = _dxgi_grab(hwnd, wt.RECT(*bounds), exact_output=True)
    return image if user32.GetForegroundWindow() == hwnd else None


def _focus_helper():
    """A 1x1, nearly transparent, topmost window that takes focus so the game is composed again."""
    import tkinter as tk
    root = tk.Tk()
    root.overrideredirect(True)
    root.attributes("-topmost", True)
    root.attributes("-alpha", 0.01)
    root.geometry("1x1+0+0")
    root.update()
    helper = user32.GetParent(root.winfo_id()) or root.winfo_id()
    raise_window(helper)
    root.focus_force()
    root.update()
    return root


def capture(hwnd, settle=0.25):
    global last_foreground, last_method
    before = user32.GetForegroundWindow()
    rect = wt.RECT()
    if _dxcam_available():
        helper = None
        try:
            try:
                helper = _focus_helper()
            except Exception:  # noqa: BLE001 (no Tk: grab anyway)
                helper = None
            time.sleep(settle)
            last_foreground = user32.GetForegroundWindow() == hwnd
            user32.GetWindowRect(hwnd, ctypes.byref(rect))
            img = _dxgi_grab(hwnd, rect)
        finally:
            if helper is not None:
                helper.destroy()
            if before:
                raise_window(before)
        if img is not None:
            last_method = "dxgi"
            return img
    # Without dxcam: raise the game and read the screen (may be a stale frame for a focused DX12/Vulkan game).
    try:
        if before != hwnd:
            raise_window(hwnd)
            time.sleep(settle)
        last_foreground = user32.GetForegroundWindow() == hwnd
        user32.GetWindowRect(hwnd, ctypes.byref(rect))
        last_method = "gdi"
        return ImageGrab.grab(bbox=(rect.left, rect.top, rect.right, rect.bottom), all_screens=True)
    finally:
        if before and before != hwnd:
            raise_window(before)


def save(img, path, scale):
    if scale != 1.0:
        img = img.resize((int(img.width * scale), int(img.height * scale)), Image.LANCZOS)
    img.save(path)
    lo, hi = img.convert("L").getextrema()
    print(f"{time.strftime('%H:%M:%S')} {path}: {img.width}x{img.height}, brightness {lo}..{hi}", flush=True)
    return hi >= 8


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("out")
    ap.add_argument("--title", default="Red Dead Redemption 2")
    ap.add_argument("--scale", type=float, default=0.5)
    ap.add_argument("--every", type=float, default=0)
    ap.add_argument("--count", type=int, default=1)
    a = ap.parse_args()
    hwnd = find(a.title)
    if a.count <= 1:
        ok = save(capture(hwnd), a.out, a.scale)
    else:
        os.makedirs(a.out, exist_ok=True)
        ok = True
        for i in range(a.count):
            ok &= save(capture(hwnd), os.path.join(a.out, f"{i:03d}.png"), a.scale)
            if i + 1 < a.count:
                time.sleep(a.every)
    if not ok:
        print("warning: a black frame (minimized, or exclusive fullscreen)", file=sys.stderr)
        return 2
    return 0


if __name__ == "__main__":
    sys.exit(main())
