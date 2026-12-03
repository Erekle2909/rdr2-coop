"""Screenshot of the RDR2 window for in-game checks.

The game (borderless windowed, pauseOnFocusLoss off) is brought to the front for the
grab and the window that had focus gets it back right after, so a run takes it away
for a fraction of a second. Flip-model DX12/Vulkan windows can't be read while
covered (PrintWindow returns black frames), hence the brief raise.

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


_dxcam = None
last_foreground = None   # whether the game was in front for the last capture (a covered DX12 window gives an old frame)
last_method = None


def _dxgi_grab(rect):
    """Desktop Duplication (pip install dxcam), when available: sees what DX12/Vulkan present, where GDI can hand back
    the last frame it saw. None when dxcam isn't installed or has no new frame."""
    global _dxcam
    try:
        import dxcam
    except ImportError:
        return None
    try:
        if _dxcam is None:
            _dxcam = dxcam.create(output_color="RGB")
        frame = None
        for _ in range(10):
            frame = _dxcam.grab(region=(max(0, rect.left), max(0, rect.top), rect.right, rect.bottom))
            if frame is not None:
                break
            time.sleep(0.03)
        return Image.fromarray(frame) if frame is not None else None
    except Exception:  # noqa: BLE001 (several monitors, odd rects: fall back to GDI)
        return None


def capture(hwnd, settle=0.25):
    global last_foreground, last_method
    before = user32.GetForegroundWindow()
    try:
        if before != hwnd:
            raise_window(hwnd)
            time.sleep(settle)
        last_foreground = user32.GetForegroundWindow() == hwnd
        rect = wt.RECT()
        user32.GetWindowRect(hwnd, ctypes.byref(rect))
        img = _dxgi_grab(rect)
        last_method = "dxgi" if img is not None else "gdi"
        return img if img is not None else ImageGrab.grab(bbox=(rect.left, rect.top, rect.right, rect.bottom), all_screens=True)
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
