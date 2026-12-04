"""Select an offered Story checkpoint skip using the game's visible PC fail-screen button."""
import ctypes
from ctypes import wintypes
import json
from pathlib import Path
import subprocess
import time

import rdr2_mcp as bridge


def remaining(deadline, maximum):
    seconds = maximum if deadline is None else min(maximum, deadline - time.monotonic())
    if seconds <= 0:
        raise RuntimeError("Checkpoint setup reached its overall deadline")
    return seconds


def call(method, path, deadline):
    value = bridge.call(method, path, timeout=remaining(deadline, 5))
    if not value.get("ok"):
        raise RuntimeError(f"{path}: {value.get('error', 'unavailable')}")
    return value


def wait(check, seconds, detail, deadline):
    end = time.monotonic() + remaining(deadline, seconds)
    while time.monotonic() < end:
        value = check()
        if value:
            return value
        time.sleep(max(0, min(.4, end - time.monotonic())))
    raise RuntimeError(detail)


def button_words(words):
    for i, word in enumerate(words[:-1]):
        following = words[i + 1]
        if word["text"].strip().lower() != "skip" or following["text"].strip().lower() != "checkpoint":
            continue
        height = max(word["height"], following["height"])
        gap = following["x"] - word["x"] - word["width"]
        if abs(word["y"] - following["y"]) > height / 2 or not -2 <= gap <= height * 2:
            continue
        return word, following
    return None


def press_skip(mission, out, checkpoint, choices, deadline):
    import winshot
    hwnd = winshot.find("Red Dead Redemption 2")
    image = winshot.capture(hwnd)
    if winshot.last_method != "dxgi":
        raise RuntimeError("A current DXGI game frame is required to locate Skip Checkpoint; install dxcam for winshot")
    path = out / f"checkpoint-{checkpoint}-skip.png"
    image.save(path)
    helper = Path(__file__).with_name("read_game_text.ps1")
    try:
        rows = subprocess.check_output(["powershell", "-NoProfile", "-File", str(helper), "-ImagePath", str(path.resolve())],
                                       text=True, creationflags=subprocess.CREATE_NO_WINDOW, timeout=remaining(deadline, 12))
    except subprocess.SubprocessError as exc:
        raise RuntimeError(f"Could not read the native skip button on {path.name}: {exc}") from exc
    match = button_words(json.loads(rows))
    if match is None:
        raise RuntimeError(f"Skip Checkpoint label was not identified in {path.name}")
    left, right = match
    x = int((left["x"] + right["x"] + right["width"]) / 2)
    y = int(left["y"] + left["height"] / 2)
    u = winshot.user32
    previous = u.GetForegroundWindow()
    mouse = wintypes.POINT()
    u.GetCursorPos(ctypes.byref(mouse))
    try:
        winshot.raise_window(hwnd)
        time.sleep(.25)
        story = call("GET", "/mission/story", deadline)
        if u.GetForegroundWindow() != hwnd or story["running"] != mission or story.get("failChoices") != choices:
            raise RuntimeError("The game or its offered fail-screen button changed")
        rect = wintypes.RECT()
        u.GetWindowRect(hwnd, ctypes.byref(rect))
        if (image.width, image.height) != (rect.right - rect.left, rect.bottom - rect.top):
            raise RuntimeError("Game viewport changed after reading the button")
        u.SetCursorPos(rect.left + x, rect.top + y)
        time.sleep(.25)
        if u.GetForegroundWindow() != hwnd:
            raise RuntimeError("Game focus changed before pressing Skip Checkpoint")
        if remaining(deadline, 2) < 1.3:
            raise RuntimeError("Insufficient time to press the offered checkpoint button")
        u.mouse_event(2, 0, 0, 0, 0)
        try:
            time.sleep(1.3)
        finally:
            u.mouse_event(4, 0, 0, 0, 0)
    finally:
        u.SetCursorPos(mouse.x, mouse.y)
        if previous and previous != hwnd:
            winshot.raise_window(previous)


def skip_offered_checkpoint(bot, mission, checkpoint, expected, out, record, *, deadline=None):
    """A joined bots_live.Bot stays connected. record(**fields) logs each native offer and verified destination."""
    def source_active():
        state = call("GET", "/state", deadline)
        if (expected <= checkpoint or state["mission"]["running"] != mission or state["mission"]["checkpoint"] != checkpoint
                or state["session"]["role"] != "host" or state["session"]["players"] != 2):
            raise RuntimeError("The requested source checkpoint and duo Story host must be active")
    source_active()
    joined = bot.wait_for("joined", remaining(deadline, 1))
    if not joined:
        raise RuntimeError("The checkpoint fixture needs its joined guest")
    guest = joined["id"]
    for attempt in range(1, 4):
        source_active()
        bot.send({"cmd": "down"})
        try:
            wait(lambda: any(p["id"] == guest and p.get("downed") for p in call("GET", "/net", deadline)["roster"]),
                 8, "Host did not acknowledge the guest going down", deadline)
            if not call("GET", "/mission/story", deadline)["failScreen"]:
                source_active()
                call("POST", "/mission/fail", deadline)
            failed = wait(lambda: call("GET", "/mission/story", deadline).get("failChoices"), 40,
                          "The native fail screen did not appear", deadline)
            record(mission=mission, sourceCheckpoint=checkpoint, failure=attempt, offered=failed)
            source_active()
            skipping = failed["skip"]
            if skipping:
                if failed["nextCheckpoint"] != expected:
                    raise RuntimeError(f"The offered destination {failed['nextCheckpoint']} differs from the requested checkpoint {expected}")
                press_skip(mission, out, checkpoint, failed, deadline)
            else:
                call("POST", "/mission/retry-checkpoint", deadline)
        finally:
            bot.send({"cmd": "up"})

        def restored():
            state = call("GET", "/state", deadline)
            m, p, screen = state["mission"], state["player"], state["screen"]
            return (m["running"] == mission and m["checkpoint"] == (expected if skipping else checkpoint)
                    and p and p["control"] and not p["dead"] and not p["down"] and not screen["loading"]
                    and not screen["fadedOut"] and not call("GET", "/mission/story", deadline)["failScreen"])

        wait(restored, 110, "Native retry/skip did not restore the expected playable checkpoint", deadline)
        if skipping:
            record(mission=mission, skippedCheckpoint=checkpoint, restoredCheckpoint=expected)
            return
    raise RuntimeError("The game did not offer Skip Checkpoint after three failures")
