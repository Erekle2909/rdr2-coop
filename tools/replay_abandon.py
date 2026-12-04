"""Exit a reserved hunting1 replay through its English Story Log and native Cancel Mission.

The caller supplies the original replay receipt, host PID/ID and pre-launch completed
count. Call after test guests leave. Unrecognized menus stop with the captured frame.
"""
import ctypes
from ctypes import wintypes
from dataclasses import dataclass
from pathlib import Path
import time

from PIL import Image, ImageDraw

import rdr2_mcp as bridge
import replay_checkpoint as ui


LOG_MISSIONS = {"hunting1": (18, "exit pursued by a bruised ego")}


@dataclass(frozen=True)
class Reservation:
    process_id: int
    host_id: int
    mission: str
    record: int
    title: str
    request_id: str
    finished: int

    @classmethod
    def from_receipt(cls, receipt, process_id, host_id, finished):
        token, mission = receipt.get("requestId"), receipt.get("replaying")
        record, title = LOG_MISSIONS.get(mission, (None, None))
        if (receipt.get("ok") is not True or not title or receipt.get("record") != record
                or not isinstance(token, str) or len(token) != 32 or any(c not in "0123456789abcdef" for c in token)
                or process_id <= 0 or host_id <= 0 or finished < 1):
            raise ValueError("Expected the original completed hunting1 replay receipt and host identity")
        return cls(process_id, host_id, mission, record, title, token, finished)


def _request(method, path, deadline, params=None):
    answer = bridge.call(method, path, params, timeout=ui.remaining(deadline, 5))
    if answer.get("ok") is not True:
        raise RuntimeError(f"{path}: {answer.get('error', 'unavailable')}")
    return answer


def _read(bound, deadline):
    state = _request("GET", "/state", deadline)
    story = _request("GET", "/mission/story", deadline)
    handoff = _request("GET", "/mission/mud3-handoff", deadline)
    log = _request("GET", "/global", deadline, {"index": 1898068})["ints"][0]
    session, player = state["session"], state["player"]
    replay = story.get("replay") or {}
    if (handoff["processId"] != bound.process_id or session["role"] != "host"
            or session["players"] != 1 or session["partyMembers"] or session["myId"] != bound.host_id
            or session["hostId"] != bound.host_id or story["finished"] != bound.finished
            or (replay.get("name"), replay.get("record"), replay.get("requestId")) != (bound.mission, bound.record, bound.request_id)
            or replay.get("state") != "running" or replay["error"] is not None
            or story["running"] not in (bound.mission, None) or state["mission"]["running"] not in (bound.mission, None)
            or handoff["gameMode"] != -1 or not player or player["dead"] or player["down"] or player["health"] <= 0):
        raise RuntimeError("The reserved replay, Story host, completed count or living player changed")
    s = state["screen"]
    ready = player["control"] and player["visible"] and not any(s[k] for k in ("loading", "cutscene", "fadingOut", "fadedOut", "fadingIn"))
    in_replay = bool(handoff["stageFlags"] & (1 << 15))
    at_record = in_replay and handoff["stageRecord"] == bound.record
    phase, message = "transition", 0
    if story["failScreen"]:
        # short_update func_2313 dispatches only its live message. func_3368 gates Cancel on bit 64.
        fail = _request("GET", "/global", deadline, {"index": 1347343, "count": 12})["ints"]
        message = story["failChoices"]["message"]
        if story["failRecord"] != bound.record or not at_record:
            raise RuntimeError("The native fail screen belongs to a different stage")
        if (not handoff["pauseMenu"] and not s["loading"] and not log and message > 0
                and fail[0] == 2 and fail[2] == bound.record and not (fail[11] & (64 | 38))):
            phase = "fail"
    elif at_record and story["running"] == state["mission"]["running"] == bound.mission and not s["loading"]:
        if log == 1:
            phase = "log"
        elif log == 0 and ready and not handoff["pauseMenu"]:
            phase = "playing"
    elif (not in_replay and not replay["launcherRunning"] and story["running"] is None
          and state["mission"]["running"] is None and not log and not handoff["pauseMenu"] and ready):
        phase = "returned"
    return phase, message, player["health"], session["partyId"]


def _label(words, phrase):
    result = []
    for i in range(len(words) - len(phrase) + 1):
        row = words[i:i + len(phrase)]
        if [w["text"].strip().lower() for w in row] != phrase:
            continue
        if all(abs(a["y"] + a["height"] - b["y"] - b["height"]) <= max(a["height"], b["height"]) * .5
               and -2 <= b["x"] - a["x"] - a["width"] <= 2 * max(a["height"], b["height"]) for a, b in zip(row, row[1:])):
            result.append(row[-1])
    return result


def _backspace(image, word):
    # The recorded PC Cancel key is a straight left arrow in a 44:29 white keycap.
    h = round(word["height"])
    if h < 5:
        return False
    x, y = round(word["x"] + word["width"]), round(word["y"])
    region = image.crop((x, y - h, x + 5*h, y + 2*h)).convert("L")
    white = region.point(lambda v: 255 if v >= 170 else 0)
    mid = h + h//2
    start = next((i for i in range(h+1) if white.getpixel((i, mid))), None)
    if start is None:
        return False
    ImageDraw.floodfill(white, (start, mid), 128)
    box = white.point(lambda v: 255 if v == 128 else 0).getbbox()
    bw, bh = box[2] - box[0], box[3] - box[1]
    if not h < bh < 2.4*h or abs(bw/bh - 44/29) > .12:
        return False
    cap = region.crop(box).resize((44, 29), Image.Resampling.BILINEAR)
    ink = cap.point(lambda v: 255 if v < 125 else 0)
    arrow = ink.getbbox()
    if not arrow or any(abs(a-b) > 2 for a, b in zip(arrow, (5, 11, 39, 18))):
        return False
    shape = ink.crop(arrow).resize((34, 7), Image.Resampling.NEAREST).tobytes()
    rows = [(5,6), (4,6), (2,6), (0,34), (1,34), (2,6), (4,6)]
    expected = [lo <= x < hi for lo, hi in rows for x in range(34)]
    return sum(bool(v) and p for v, p in zip(shape, expected)) >= .74 * sum(bool(v) or p for v, p in zip(shape, expected))


def menu_key(image, words, phase, title):
    if phase == "fail":
        retry, cancel = _label(words, ["retry", "checkpoint"]), _label(words, ["cancel", "mission"])
        if (len(retry) == len(cancel) == 1 and retry[0]["y"] > image.height*.7 and cancel[0]["y"] > image.height*.7
                and ui.matches_keycap(image, retry[0], "Retry") and _backspace(image, cancel[0])):
            return 0x08
        return None
    if phase != "log" or len(_label(words, ["log"])) != 1 or len(_label(words, title.split())) != 1:
        return None
    labels = _label(words, ["abandon", "mission"]) or _label(words, ["abandon"])
    if len(labels) != 1 or labels[0]["y"] < image.height*.65:
        return None
    last = labels[0]
    box = tuple(round(v) for v in (last["x"], last["y"], last["x"]+last["width"], last["y"]+last["height"]))
    if box[2] <= box[0] or box[3] <= box[1] or image.crop(box).convert("L").getextrema()[1] < 200:
        return None
    # Only keys whose rendered shapes have been measured in a native menu are eligible.
    if _backspace(image, last):
        return 0x08
    if ui.matches_keycap(image, last, "Retry"):
        return 0x0D
    return None


def _window(bound):
    import winshot
    u = winshot.user32
    hwnd = winshot.find("Red Dead Redemption 2")
    u.GetWindowThreadProcessId.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.DWORD)]
    u.GetClientRect.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.RECT)]
    u.ClientToScreen.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.POINT)]
    def focused(require_foreground=True):
        pid = wintypes.DWORD()
        u.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
        if pid.value != bound.process_id or (require_foreground and u.GetForegroundWindow() != hwnd):
            raise RuntimeError("The reserved Story window lost foreground")
        return True
    focused()
    return winshot, hwnd, focused


def _press_visible(bound, out, phase, verify, deadline):
    winshot, hwnd, focused = _window(bound)
    u = winshot.user32
    bounds = ui.client_bounds(u, hwnd)
    def compose(capture):
        return ui.capture_while_composed(u, hwnd, bounds, deadline, lambda: focused(False), verify, capture)

    key = None
    for attempt in (1, 2):
        verify()
        image, path, words = ui.read_button(winshot, hwnd, "abandon-"+phase, Path(out), bound.record, attempt,
                                           deadline, bounds, focused, compose=compose)
        seen = menu_key(image, words, phase, bound.title)
        if seen is None or (key is not None and key != seen):
            raise RuntimeError(f"Cannot verify the English {phase} action and displayed binding in {path.name}")
        key = seen
    verify()
    focused()
    # A held Enter from the Log could carry into Retry on the next modal. Give the Log
    # one tap; if the template requires a hold, its native fail message will stay absent.
    duration = .10 if phase == "log" else 1.6
    if ui.client_bounds(u, hwnd) != bounds or u.GetAsyncKeyState(key) & 0x8000 or ui.remaining(deadline, duration) < duration:
        raise RuntimeError("Viewport, keyboard or deadline changed before the menu input")
    scan = u.MapVirtualKeyW(key, 0)
    u.keybd_event(key, scan, 0, 0)
    try:
        until = time.monotonic() + duration
        while time.monotonic() < until:
            focused()
            time.sleep(.025)
    finally:
        u.keybd_event(key, scan, 2, 0)
    return path.name


def abandon_replay(receipt, process_id, host_id, finished, out, deadline):
    """Return evidence only after sustained native Story control. Never repeat an input."""
    bound = Reservation.from_receipt(receipt, process_id, host_id, finished)
    first = _read(bound, deadline)
    health, party = first[2:]
    def read():
        phase, message, now_health, now_party = _read(bound, deadline)
        if now_health < health or now_party != party:
            raise RuntimeError("Host health decreased or the original solo party changed during cleanup")
        return phase, message
    phase, msg = first[:2]
    evidence = {}
    if phase == "transition":
        def settled():
            value = read()
            return value if value[0] != "transition" else None
        phase, msg = ui.wait(settled, 8, "Replay cleanup could not identify an active mission, Log, fail offer or returned Story", deadline)
    if phase == "returned":
        time.sleep(ui.remaining(deadline, .6))
        if read()[0] != "returned":
            raise RuntimeError("The initial playable Story state did not persist")
        return dict(finished=bound.finished, returnedToStory=True, alreadyReturned=True)
    if phase == "playing":
        _, _, focused = _window(bound)
        if read() != (phase, msg):
            raise RuntimeError("The replay moved before opening its Log")
        focused()
        _request("POST", "/act/prompt", deadline, {"control": "INPUT_PLAYER_MENU", "group": 2, "ms": 120})
        ui.wait(lambda: read()[0] == "log", 5, "The native Story Log did not open", deadline)
        phase, msg = "log", 0
    if phase == "log":
        def verify_log():
            if read() != ("log", 0):
                raise RuntimeError("The native Story Log changed during recognition")
        evidence["abandonFrame"] = _press_visible(bound, out, "log", verify_log, deadline)
        _, msg = ui.wait(lambda: (s if (s := read())[0] == "fail" else None), 30,
                         "Abandon did not produce a native fail offer for the reserved replay", deadline)
        phase = "fail"
    if phase != "fail":
        raise RuntimeError(f"Replay cleanup requires an active mission, its Log or its own cancelable fail offer; observed {phase}")
    def verify_fail():
        if read() != ("fail", msg):
            raise RuntimeError("The native fail offer changed during recognition")
    evidence["cancelFrame"] = _press_visible(bound, out, "fail", verify_fail, deadline)
    ui.wait(lambda: read()[0] == "returned", 60, "Native Cancel did not return to playable Story", deadline)
    time.sleep(ui.remaining(deadline, .6))
    if read()[0] != "returned":
        raise RuntimeError("Story control did not remain available after Cancel")
    return dict(evidence, message=msg, finished=bound.finished, returnedToStory=True)
