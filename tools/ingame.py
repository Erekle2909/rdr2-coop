"""In-game checks against a running RDR2 with the mod, without touching the keyboard.

Needs the game running in Story Mode, borderless windowed, with "pause on focus loss" off,
and the mod hosting locally ([Coop] RunServer=Yes). Each step briefly raises the game
window for a key press or a screenshot, then gives focus back.

    python tools/ingame.py deploy            # build, copy the DLL into the game, reload (Insert), wait for start
    python tools/ingame.py reload            # just the reload
    python tools/ingame.py shot [out.png]    # one screenshot
    python tools/ingame.py ff [--no-deploy]  # friendly fire: bot shoots us twice, screenshots, log checks
    python tools/ingame.py weapons [--no-deploy]  # bot holds a dozen weapons in turn: its stand-in shows each, no cycling

Artifacts go to .ingame/<time>-<name>/ (screenshots, bot output, the mod log lines of the run).
"""
import argparse
import os
import re
import shutil
import subprocess
import sys
import threading
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
GAME = os.environ.get("RDR2_GAME", r"C:\Program Files (x86)\Steam\steamapps\common\Red Dead Redemption 2")
MOD_DIR = os.path.join(GAME, "RDR2Coop")
SCRIPTS = os.path.join(GAME, "scripts")
MOD_LOG = os.path.join(SCRIPTS, "RDR2Coop.log")
CORE_LOG = os.path.join(SCRIPTS, "RDR2Coop.Core.log")
INI = os.path.join(SCRIPTS, "RDR2Coop.ini")
RELOAD_TRIGGER = os.path.join(SCRIPTS, "RDR2Coop.reload")
CMD_FILE = os.path.join(SCRIPTS, "RDR2Coop.cmd")
STATUS_FILE = os.path.join(SCRIPTS, "RDR2Coop.status.json")
TITLE = "Red Dead Redemption 2"
VK = {"insert": 0x2D, "f10": 0x79, "f9": 0x78, "escape": 0x1B, "enter": 0x0D, "backspace": 0x08, "q": 0x51, "e": 0x45,
      "up": 0x26, "down": 0x28, "left": 0x25, "right": 0x27}
EXTENDED = {0x2D, 0x25, 0x26, 0x27, 0x28}


def log(msg):
    print(time.strftime("%H:%M:%S"), msg, flush=True)


def run_dir(name):
    d = os.path.join(REPO, ".ingame", time.strftime("%Y%m%d-%H%M%S") + "-" + name)
    os.makedirs(d, exist_ok=True)
    return d


def ini_value(section, key):
    cur = None
    for line in open(INI, encoding="utf-8-sig", errors="replace"):
        line = line.strip()
        if line.startswith("[") and line.endswith("]"):
            cur = line[1:-1]
        elif cur == section and "=" in line and not line.startswith(";"):
            k, v = line.split("=", 1)
            if k.strip().lower() == key.lower():
                return v.strip()
    return None


class LogTail:
    """Lines a log gains from now on (the mod's logs only grow while the game runs)."""

    def __init__(self, path):
        self.path = path
        self.pos = os.path.getsize(path) if os.path.exists(path) else 0

    def new(self):
        if not os.path.exists(self.path):
            return []
        size = os.path.getsize(self.path)
        if size < self.pos:   # rotated
            self.pos = 0
        with open(self.path, "rb") as f:
            f.seek(self.pos)
            data = f.read()
        self.pos += len(data)
        return data.decode("utf-8", "replace").splitlines()

    def wait_for(self, pattern, timeout, seen=None):
        rx = re.compile(pattern)
        seen = seen if seen is not None else []
        for line in seen:   # read already, by an earlier wait on the same lines
            if rx.search(line):
                return line
        deadline = time.time() + timeout
        while time.time() < deadline:
            batch = self.new()
            seen.extend(batch)   # keep the whole batch: a later wait may need lines after the match
            for line in batch:
                if rx.search(line):
                    return line
            time.sleep(0.25)
        return None


def press(name, hold=0.08):
    import winshot
    u = winshot.user32
    vk = VK[name]
    hwnd = winshot.find(TITLE)
    before = u.GetForegroundWindow()
    try:
        if before != hwnd:
            winshot.raise_window(hwnd)
            time.sleep(0.3)
        if u.GetForegroundWindow() != hwnd:
            raise SystemExit("could not bring the game to the front")
        sc = u.MapVirtualKeyW(vk, 0)
        ext = 0x1 if vk in EXTENDED else 0
        u.keybd_event(vk, sc, ext, 0)
        time.sleep(hold)
        u.keybd_event(vk, sc, ext | 0x2, 0)
        time.sleep(0.2)
    finally:
        if before and before != hwnd:
            winshot.raise_window(before)


def reload_mod(timeout=60):
    core, mod = LogTail(CORE_LOG), LogTail(MOD_LOG)
    seen = []
    # Prefer file-triggered reload (works from any isolated desktop without key injection).
    try:
        with open(RELOAD_TRIGGER, "w", encoding="utf-8") as f:
            f.write("reload\n")
    except OSError:
        pass
    triggered = core.wait_for(r"Reloading scripts", 4, seen)
    if not triggered:
        if os.path.exists(RELOAD_TRIGGER):
            try:
                os.remove(RELOAD_TRIGGER)
            except OSError:
                pass
        press("insert")
        triggered = core.wait_for(r"Reloading scripts", 10, seen)
    if not triggered:
        raise SystemExit("the game did not take the reload trigger (is Story Mode loaded?)")
    after = seen[next(i for i, l in enumerate(seen) if "Reloading scripts" in l) + 1:]
    if not core.wait_for(r"Started script RDR2Coop\.Mod\.CoopScript", timeout, after):
        raise SystemExit("the mod did not start again; see " + CORE_LOG)
    line = mod.wait_for(r"RDR2 Co-op .*\(protocol", 20)
    log("mod running: " + (line.split(" ", 2)[2] if line else "(no version line yet)"))


def build():
    log("building the mod")
    r = subprocess.run(["dotnet", "build", "src/RDR2Coop.csproj", "-c", "Release", "-f", "net9.0", "-nologo", "-v", "q"],
                       cwd=REPO, capture_output=True, text=True)
    if r.returncode != 0:
        print(r.stdout[-4000:], r.stderr[-2000:])
        raise SystemExit("build failed")


def build_bot():
    r = subprocess.run(["dotnet", "build", "tools/FakePlayer.csproj", "-c", "Release", "-o", "tools/bin/Release",
                        "-nologo", "-v", "q"], cwd=REPO, capture_output=True, text=True)
    if r.returncode != 0:
        print(r.stdout[-4000:])
        raise SystemExit("FakePlayer build failed")


def deploy():
    build()
    src = os.path.join(REPO, "src", "bin", "Release", "net9.0", "RDR2Coop.dll")
    dst = os.path.join(MOD_DIR, "RDR2Coop.dll")
    if os.path.exists(dst):
        shutil.copy2(dst, dst + ".prev")
    shutil.copy2(src, dst)
    log("copied RDR2Coop.dll into the game (previous one kept as RDR2Coop.dll.prev)")
    reload_mod()


def shots(out_dir, every, stop):
    import winshot
    hwnd = winshot.find(TITLE)
    i = 0
    while not stop.is_set():
        try:
            winshot.save(winshot.capture(hwnd), os.path.join(out_dir, f"shot-{i:03d}.png"), 0.5)
        except SystemExit as e:
            log(f"screenshot failed: {e}")
        i += 1
        stop.wait(every)


def bot(mode, secs, out_path, extra=()):
    server = ini_value("Coop", "Server") or "127.0.0.1"
    port = ini_value("Coop", "Port") or "27460"
    password = ini_value("Coop", "Password") or ""
    args = ["dotnet", os.path.join(REPO, "tools", "bin", "Release", "FakePlayer.dll"), server, port, password,
            "partner", mode, *extra]
    with open(out_path, "w", encoding="utf-8") as out:
        p = subprocess.Popen(args, cwd=REPO, stdout=out, stderr=subprocess.STDOUT)
        try:
            p.wait(secs)
        except subprocess.TimeoutExpired:
            p.terminate()
            try:
                p.wait(5)
            except subprocess.TimeoutExpired:
                p.kill()
    return open(out_path, encoding="utf-8", errors="replace").read()


def check(results, name, ok, detail=""):
    results.append((name, ok, detail))
    log(("PASS " if ok else "FAIL ") + name + (f": {detail}" if detail else ""))


def cmd_ff(a):
    if not (ini_value("Gameplay", "FriendlyFire") or "").lower().startswith("y"):
        raise SystemExit("[Gameplay] FriendlyFire is not Yes in " + INI)
    if not a.no_deploy:
        deploy()
    build_bot()
    d = run_dir("ff")
    mod = LogTail(MOD_LOG)
    stop = threading.Event()
    t = threading.Thread(target=shots, args=(d, a.every, stop), daemon=True)
    t.start()
    log("bot joins, stands 5 m away, aims and shoots twice (6 s apart)")
    out = bot("ff", 22, os.path.join(d, "bot.txt"))
    time.sleep(2)
    stop.set()
    t.join()
    lines = mod.new()
    with open(os.path.join(d, "mod.log"), "w", encoding="utf-8") as f:
        f.write("\n".join(lines))

    results = []
    sent = re.findall(r"ff: shot player \d+ for 35", out)
    check(results, "bot joined and fired twice", len(sent) == 2, f"{len(sent)} shots")
    took = [l for l in lines if re.search(r"friendly fire: .* hit us for \d+", l)]
    check(results, "the game took both hits", len(took) == 2, f"{len(took)} hits")
    drops = [tuple(map(int, m)) for l in lines for m in re.findall(r"friendly fire: (?:health|.*\(health) (\d+) -> (\d+)", l)]
    check(results, "our health went down on each hit", len(drops) == 2 and all(after < before for before, after in drops),
          ", ".join(f"{b}->{a}" for b, a in drops) or "no health lines")
    missed = [l for l in lines if "bullet missed" in l]
    if missed:
        log(f"note: {len(missed)} bullet(s) missed and were applied directly")
    ignored = [l for l in lines if "friendly fire: ignored" in l]
    check(results, "no hit refused", not ignored, ignored[0] if ignored else "")
    downed = [l for l in lines if re.search(r"(?i)\bdown\b.*shot by", l)]
    check(results, "two body shots don't down us", not downed, downed[0] if downed else "")
    uploads = [l for l in lines if "logs: sent" in l]
    check(results, "no logs uploaded", not uploads, uploads[0] if uploads else "")
    errors = [l for l in lines if re.search(r"(?i)exception|tick failed", l)]
    check(results, "no exceptions in the mod log", not errors, errors[0] if errors else "")

    failed = [r for r in results if not r[1]]
    log(f"{len(results) - len(failed)}/{len(results)} passed; artifacts in {os.path.relpath(d, REPO)}")
    return 1 if failed else 0


WEAPONS = ["weapon_revolver_cattleman", "weapon_repeater_carbine", "weapon_revolver_doubleaction", "weapon_revolver_schofield",
           "weapon_rifle_springfield", "weapon_shotgun_sawedoff", "weapon_revolver_lemat", "weapon_revolver_cattleman_mexican",
           "weapon_bow", "weapon_melee_lantern", "weapon_lasso", "weapon_shotgun_pump"]   # tools/FakePlayer.cs WeaponsMode.List


def joaat(name):
    h = 0
    for c in name.lower().encode():
        h = (h + c) & 0xFFFFFFFF
        h = (h + (h << 10)) & 0xFFFFFFFF
        h ^= h >> 6
    h = (h + (h << 3)) & 0xFFFFFFFF
    h ^= h >> 11
    return (h + (h << 15)) & 0xFFFFFFFF


def cmd_weapons(a):
    """The 3 Dec report (the host's weapons cycled on the guest's screen) and issue #7: the bot walks round us
    holding each weapon for 12 s, aiming for the last 5; its stand-in must show each one, with its hand changing a
    few times at most, and never sit in the 5 s retry loop."""
    if not a.no_deploy:
        deploy()
    build_bot()
    d = run_dir("weapons")
    mod = LogTail(MOD_LOG)
    stop = threading.Event()
    t = threading.Thread(target=shots, args=(d, a.every, stop), daemon=True)
    t.start()
    secs = len(WEAPONS) * 12 + 25
    log(f"bot joins and walks round us holding {len(WEAPONS)} weapons in turn ({secs} s)")
    out = bot("weapons", secs, os.path.join(d, "bot.txt"))
    time.sleep(2)
    stop.set()
    t.join()
    lines = mod.new()
    with open(os.path.join(d, "mod.log"), "w", encoding="utf-8") as f:
        f.write("\n".join(lines))

    results = []
    held = re.findall(r"weapons: holds (\w+)", out)
    check(results, "bot joined and held every weapon", set(WEAPONS) <= set(held), f"{len(set(held))}/{len(WEAPONS)}")
    shown = {}
    for l in lines:
        m = re.search(r"weapon ([0-9A-F]{8}) for .* shown in (\d+) ms \(their stand-in holds ([0-9A-F]{8}), hand changed (\d+) times", l)
        if m:
            shown.setdefault(int(m.group(1), 16), []).append((int(m.group(2)), m.group(3), int(m.group(4))))
        m = re.search(r"weapon ([0-9A-F]{8}) for .* not shown in 5 s .*hand changed (\d+) times\); it holds ([0-9A-F]{8}) of the same kind", l)
        if m:   # one the game won't give at all (the LeMat): the base gun of its kind instead
            shown.setdefault(int(m.group(1), 16), []).append((5000, m.group(3) + " (same kind)", int(m.group(2))))
    for w in WEAPONS:
        got = shown.get(joaat(w))
        detail = ", ".join(f"{ms} ms, holds {h}, hand changed {n}x" for ms, h, n in got) if got else "never shown"
        check(results, f"{w} shown, hand steady", bool(got) and all(n <= 4 for _, _, n in got), detail)
    stuck = [l for l in lines if "not shown in 5 s" in l and "of the same kind instead" not in l]
    check(results, "no weapon left with the wrong gun or empty hands", not stuck, stuck[0] if stuck else "")
    flips = [l for l in lines if "aiming with the stand-in's" in l]
    check(results, "aiming: the stand-in's gun doesn't flip", len(flips) <= len(WEAPONS) // 2, f"{len(flips)} mismatch lines")
    errors = [l for l in lines if re.search(r"(?i)exception|tick failed", l)]
    check(results, "no exceptions in the mod log", not errors, errors[0] if errors else "")

    failed = [r for r in results if not r[1]]
    log(f"{len(results) - len(failed)}/{len(results)} passed; artifacts in {os.path.relpath(d, REPO)}")
    return 1 if failed else 0


def main():
    ap = argparse.ArgumentParser()
    sub = ap.add_subparsers(dest="cmd", required=True)
    sub.add_parser("deploy")
    sub.add_parser("reload")
    s = sub.add_parser("shot")
    s.add_argument("out", nargs="?")
    k = sub.add_parser("key")
    k.add_argument("name", choices=sorted(VK))
    f = sub.add_parser("ff")
    f.add_argument("--no-deploy", action="store_true")
    f.add_argument("--every", type=float, default=2.0)
    w = sub.add_parser("weapons")
    w.add_argument("--no-deploy", action="store_true")
    w.add_argument("--every", type=float, default=3.0)
    a = ap.parse_args()
    if a.cmd == "deploy":
        deploy()
    elif a.cmd == "reload":
        reload_mod()
    elif a.cmd == "shot":
        import winshot
        out = a.out or os.path.join(run_dir("shot"), "shot.png")
        winshot.save(winshot.capture(winshot.find(TITLE)), out, 0.5)
    elif a.cmd == "key":
        press(a.name)
    elif a.cmd == "ff":
        return cmd_ff(a)
    elif a.cmd == "weapons":
        return cmd_weapons(a)
    return 0


if __name__ == "__main__":
    sys.exit(main())
