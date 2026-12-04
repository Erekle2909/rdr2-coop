"""Opt-in hunting1 replay check of the rendered host's bow sender, witnessed by its connected guest."""
import ctypes
import json
import time

BOW = 0x88A8505C


def trial(sample, mouse, clock, sleep, record):
    identity = None
    previous = None
    aimed = drawn = False

    def observe(phase):
        nonlocal identity, previous
        n, p = sample()
        record(phase, n, p)
        if not n.get("ready"):
            raise RuntimeError(n.get("error", "The reserved hunting1 rabbit objective is unavailable"))
        ids = tuple(n.get(k) for k in ("process", "ped", "thread", "record", "party", "host", "guest"))
        if identity is not None and ids != identity:
            raise RuntimeError("The rendered actor, mission or party changed")
        identity = ids
        if (n["weapon"] != BOW or not n["regularArrows"] or p.get("playerWeapon") != BOW
                or p.get("player") != n["host"] or p.get("id") != n["guest"]
                or not 0 <= p.get("playerStateAgeMs", 9999) <= 500):
            raise RuntimeError("Requires Arthur's equipped stock bow, regular arrows and a fresh matching guest observation")
        seq, stamp = p["playerSeq"], p["playerTimeMs"]
        now = clock()
        if previous is not None:
            prev_seq, prev_stamp, prev_wall = previous
            if ((seq - prev_seq) % (2**32) > 2**31 or stamp < prev_stamp or now - prev_wall > .85
                    or stamp - prev_stamp > 850):
                raise RuntimeError("Gap or reversal in the observed host state stream")
        previous = seq, stamp, now
        return n, p

    first, peer = observe("baseline")
    ammo, shots = first["ammo"], peer["playerShots"]
    if ammo <= 0 or first["attack"] or first["aiming"] or peer["playerAiming"]:
        raise RuntimeError("Requires an idle bow with at least one ordinary arrow")

    def unchanged(phase):
        n, p = observe(phase)
        if n["ammo"] != ammo or p["playerShots"] != shots:
            raise RuntimeError("An arrow or transmitted shot was recorded before release")
        return n, p

    try:
        mouse("aim down")
        aimed = True
        until = clock() + 5
        while clock() < until:
            n, p = unchanged("aim")
            if n["attack"]:
                raise RuntimeError("Unexpected native attack while positioning aim")
            if n["aiming"] and p["playerAiming"] and n["ground"]:
                break
            if not n["ground"] and n["pitch"] > -62:
                mouse("look down")
            sleep(.1)
        else:
            raise RuntimeError("Could not aim at unobstructed nearby terrain")

        mouse("draw down")
        drawn = True
        started, first_stamp = None, None
        until = clock() + 8
        while clock() < until:
            n, p = unchanged("draw")
            if not (n["ground"] and n["aiming"] and p["playerAiming"]):
                raise RuntimeError("Lost the clear ground target or the observed aiming pose")
            if n["attack"]:
                if started is None:
                    started, first_stamp = clock(), p["playerTimeMs"]
                held_ms = p["playerTimeMs"] - first_stamp
                if clock() - started >= 5 and held_ms >= 5000:
                    break
            elif started is not None:
                raise RuntimeError("The native attack control released during the draw")
            sleep(.1)
        else:
            raise RuntimeError("Five seconds of native draw and advancing host snapshots were not observed")

        release_seq = p["playerSeq"]
        mouse("draw up")
        drawn = False
        until, confirmed = clock() + 3, None
        while clock() < until:
            n, p = observe("release")
            delta = (p["playerShots"] - shots) % 256
            if delta > 1 or ammo - n["ammo"] not in (0, 1):
                raise RuntimeError("Release changed the shot or arrow count by more than one")
            if delta == 1 and n["ammo"] == ammo - 1 and not n["attack"] and p["playerSeq"] != release_seq:
                if confirmed is None:
                    confirmed = p["playerTimeMs"]
                if p["playerTimeMs"] - confirmed >= 400:
                    return dict(actor="rendered Story host", witness="network guest", heldMs=held_ms,
                                arrowsBefore=ammo, arrowsAfter=n["ammo"], shotsBefore=shots, shotsAfter=p["playerShots"])
            elif confirmed is not None:
                raise RuntimeError("The one-arrow receipt changed after release")
            sleep(.1)
        raise RuntimeError("Release did not spend one native arrow and transmit exactly one shot")
    finally:
        try:
            if aimed:
                mouse("aim up")
        finally:
            if drawn:
                mouse("draw up")


class GameMouse:
    def __init__(self, user32, hwnd, pid):
        self.api, self.hwnd, self.pid = user32, hwnd, pid
        self.aim = False
        self.check()
        if any(user32.GetAsyncKeyState(k) & 0x8000 for k in (1, 2)):
            raise RuntimeError("A mouse button is already held")

    def check(self):
        pid = ctypes.c_ulong()
        self.api.GetWindowThreadProcessId(ctypes.c_void_p(self.hwnd), ctypes.byref(pid))
        if not self.hwnd or self.api.GetForegroundWindow() != self.hwnd or pid.value != self.pid:
            raise RuntimeError("The original game process and window must be in the foreground")

    def send(self, event):
        if event not in ("aim up", "draw up") or (event == "draw up" and self.aim):
            self.check()
        flags = {"look down": 1, "draw down": 2, "draw up": 4, "aim down": 8, "aim up": 16}
        self.api.mouse_event(flags[event], 0, 24 if event == "look down" else 0, 0, 0)
        if event in ("aim down", "aim up"):
            self.aim = event == "aim down"


def run_rendered_bow(bot, out):
    import rdr2_mcp as bridge
    import winshot

    def native():
        return bridge.call("GET", "/act/bow-observation", timeout=.65)

    start = native()
    if not start.get("ready"):
        raise RuntimeError(start.get("error", "The reserved hunting1 replay is unavailable"))
    joined = bot.wait_for("joined", .1) or {}
    if (joined.get("id"), joined.get("host")) != (start["guest"], start["host"]):
        raise RuntimeError("The observing guest did not join this Story host")
    hwnd = winshot.user32.FindWindowW(None, "Red Dead Redemption 2")
    mouse = GameMouse(winshot.user32, hwnd, start["process"])

    def sample():
        mouse.check()
        mark = len(bot.events)
        bot.send({"cmd": "status"})
        p = bot.wait_for("status", .6, since=mark)
        if not p:
            raise RuntimeError("The guest stopped reporting host snapshots")
        n = native()
        mouse.check()
        return n, p

    with (out / "rendered-host-bow.jsonl").open("x", encoding="utf-8", buffering=1) as trace:
        def record(phase, n, p):
            trace.write(json.dumps(dict(t=time.monotonic(), phase=phase, native=n, peer=p)) + "\n")

        return trial(sample, mouse.send, time.monotonic, time.sleep, record)
