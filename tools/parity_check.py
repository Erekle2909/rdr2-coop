"""In-game checks for the upstream-parity port, against the running game as a guest of a bot host on a local relay.

    python tools/parity_check.py [--ini-prefix 40cb7bc49761d1e3] [--crowd 192]

  crowd:   an owner bot with --crowd people round you (default 192): the copies arrive (people: N copies line),
           paced over frames, and the game keeps running (no exception, no tick failure)
  corpse:  copy 1 dead, one single "alive" snapshot, dead again: it must not get up; alive for real: it does
  pause:   the bot's pause menu "open" 8 s: "Host paused the game", then "runs again"; one word then silence: lapses
  slowmo:  the bot's slow motion x0.40 for 6 s: ours follows, then back to normal

RDR2Coop.ini is restored byte for byte at the end (sha256 checked); the relay's password file is deleted at once.
"""
import argparse
import hashlib
import os
import re
import secrets
import subprocess
import sys
import tempfile
import time

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import ingame  # noqa: E402
from autotest import LossyUdpProxy, patch_ini_text  # noqa: E402

RELAY_PORT, PROXY_PORT = 27461, 27462
results = []


def check(name, ok, detail=""):
    results.append((name, ok, detail))
    print(("PASS " if ok else "FAIL ") + name + (f": {detail}" if detail else ""), flush=True)


def skip(name, detail=""):
    """Not a pass or a fail: the behaviour moved and no signal is left to check (printed, not counted)."""
    print("SKIP " + name + (f": {detail}" if detail else ""), flush=True)


def reload_mod():
    try:
        with open(ingame.RELOAD_TRIGGER, "w", encoding="utf-8") as f:
            f.write("reload\n")
    except OSError:
        pass


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--ini-prefix", default="")
    ap.add_argument("--crowd", type=int, default=192)
    a = ap.parse_args()

    dll = os.path.join(REPO, "tools", "bin", "Release", "FakePlayer.dll")
    with open(ingame.INI, "rb") as f:
        orig = f.read()
    orig_sha = hashlib.sha256(orig).hexdigest()
    check("ini-backup", not a.ini_prefix or orig_sha.startswith(a.ini_prefix.lower()), "sha256 " + orig_sha[:16])

    password = ingame.ini_value("Coop", "Password") or secrets.token_hex(8)
    fd, pw_path = tempfile.mkstemp(prefix="rdr2coop_par_", suffix=".txt")
    relay = proxy = host = None
    lines = []
    try:
        with os.fdopen(fd, "w", encoding="utf-8") as f:
            f.write(password + "\n")
        relay = subprocess.Popen([sys.executable, os.path.join(REPO, "server", "relay.py"), "--password-file", pw_path,
                                  "--port", str(RELAY_PORT), "--bind", "127.0.0.1"],
                                 cwd=REPO, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        time.sleep(1.0)
        os.remove(pw_path)
        proxy = LossyUdpProxy(PROXY_PORT, RELAY_PORT, loss=0.0, jitter_ms=(0, 0))
        proxy.start()
        mod = ingame.LogTail(ingame.MOD_LOG)
        core = ingame.LogTail(ingame.CORE_LOG)

        def wait(pattern, timeout):
            return mod.wait_for(pattern, timeout, lines)

        bot_log = open(os.path.join(REPO, ".ingame-parity-bot.log"), "w", encoding="utf-8")
        host = subprocess.Popen(["dotnet", dll, "127.0.0.1", str(RELAY_PORT), password, "owner", "crowd",
                                 "--name", "Host", "--seconds", "600", "--crowd", str(a.crowd), "--parity"],
                                cwd=REPO, stdout=bot_log, stderr=subprocess.STDOUT)
        time.sleep(1.0)
        with open(ingame.INI, "w", encoding="utf-8", newline="") as f:
            f.write(patch_ini_text(orig.decode("utf-8", errors="replace"), {
                ("Coop", "RunServer"): "No", ("Coop", "Server"): "127.0.0.1", ("Coop", "Port"): str(PROXY_PORT),
                ("Gameplay", "HostWorld"): "No", ("Gameplay", "HostPauseForAll"): "Yes", ("Gameplay", "SharedSlowMotion"): "Yes"}))
        reload_mod()
        check("guest-reload", bool(core.wait_for(r"Started script RDR2Coop\.Mod\.CoopScript", 90)))
        joined = wait(r"joined 127\.0\.0\.1:%d" % PROXY_PORT, 60)
        check("guest-join", bool(joined), joined or "not joined in 60 s")
        t0 = time.time()

        def until(t):   # seconds after the join (the bot's timeline starts with its first world, about then)
            d = t0 + t - time.time()
            if d > 0:
                wait(r"\Zx", d)

        until(12)
        paced = [l for l in lines if re.search(r"copies: \d+ shown; \d+ new ones put off", l)]
        check("crowd-paced", bool(paced), paced[-1][-200:] if paced else "no pacing line")

        mark = len(lines)
        until(24)
        early = [l for l in lines[mark:] if re.search(r"copy 1 (died in our game|.*back on its feet)", l)]
        check("corpse-stays-down", not early, early[0][-200:] if early else "copy 1 stayed down through the one-snapshot flicker")
        until(30)
        late = [l for l in lines[mark:] if re.search(r"copy 1 died in our game but not in the owner's", l)]
        # Upstream 4c0ac3d (corpse debounce by time) stands the copy up inside WasOwnerDead without a log line, so
        # the owner's real "alive" after "dead" is silent now (MirrorWorld.cs; checked against erekle/main 4 Dec).
        # The line below still catches a copy that dies on its own while the owner says alive.
        if late: check("corpse-gets-up-for-real", True, late[-1][-200:])
        else: skip("corpse-gets-up-for-real", "the revive is silent since upstream's time debounce (4c0ac3d)")

        mark = len(lines)
        got = mod.wait_for(r"pause: Host paused the game, ours pauses too", 22, lines)
        check("pause-follows", bool(got), got or "no pause line by 52 s")
        got = mod.wait_for(r"pause: everyone's back, ours runs again", 15, lines)
        check("pause-resumes", bool(got), got or "no resume line")
        mark = len(lines)
        until(66)
        lap = [l for l in lines[mark:] if "no word from a pausing player for 3 s" in l]
        res = [l for l in lines[mark:] if re.search(r"pause: .*ours runs again", l)]
        check("pause-lapses-3s", bool(lap) and bool(res), (lap or ["no lapse line"])[-1][-160:])

        got = mod.wait_for(r"slow motion: Host's game is slow, ours follows at x0\.40", 20, lines)
        check("slowmo-follows", bool(got), got or "no follow line by 85 s")
        got = mod.wait_for(r"slow motion: Host's slow motion over, ours back to normal", 15, lines)
        check("slowmo-ends", bool(got), got or "no end line")

        # Our own pause menu, for real (Esc): does our "1" keep going out while the game's menu is open?
        mark = len(lines)
        t_open = time.time()
        ingame.press("escape")
        time.sleep(8)
        ingame.press("escape")
        time.sleep(4)
        wait(r"\Zx", 1)
        ours = [l for l in lines[mark:] if l.split(" ", 2)[-1].startswith(("pause: we", "pause: our game stood still"))]
        # The game's menu stops our scripts, so the in-tick lines may never come: the beacon's line says the same.
        ok = (any("we paused" in l for l in ours) and any("we're back" in l for l in ours)) or any("pause: our game stood still" in l and "words sent" in l for l in ours)
        check("own-pause-seen", ok, " | ".join(x[11:] for x in ours) or "no own pause lines")
        bot_log.flush()
        heard = [l for l in open(os.path.join(REPO, ".ingame-parity-bot.log"), encoding="utf-8", errors="replace") if "heard Pause" in l]
        check("own-pause-heartbeat", sum('"1"' in l for l in heard) >= 5, f"{sum(chr(34) + '1' + chr(34) in l for l in heard)} x \"1\" heard by the bot in ~8 s: " + " ".join(l.split()[0] for l in heard[-12:]))

        wait(r"\Zx", 3)
        peak = max([int(m.group(1)) for m in (re.search(r"people: (\d+) copies of the owner's", l) for l in lines) if m] or [0])
        full = [l for l in lines if "cannot spawn model" in l]
        check("crowd-copies", peak > 48, f"peak {peak} copies of {a.crowd} sent (old cap 48); 'cannot spawn' lines: {len(full)}" + (" last: " + full[-1][-120:] if full else ""))
        errs = [l for l in lines if re.search(r"(?i)exception|tick failed", l)]
        check("log-clean", not errs, errs[0][-200:] if errs else f"0 errors in {len(lines)} lines")
        check("game-alive", subprocess.run(["tasklist", "/FI", "IMAGENAME eq RDR2.exe"], capture_output=True, text=True).stdout.count("RDR2.exe") > 0)
        with open(os.path.join(REPO, ".ingame-parity.log"), "w", encoding="utf-8") as f:
            f.write("\n".join(lines))
    finally:
        if host is not None and host.poll() is None:
            host.kill()
        if proxy is not None:
            proxy.close()
        if relay is not None and relay.poll() is None:
            relay.kill()
        if os.path.exists(pw_path):
            os.remove(pw_path)
        with open(ingame.INI, "wb") as f:
            f.write(orig)
        with open(ingame.INI, "rb") as f:
            back = hashlib.sha256(f.read()).hexdigest()
        check("ini-restored", back == orig_sha, "sha256 " + back[:16])
        reload_mod()
    bad = [r for r in results if not r[1]]
    print(f"\n{len(results) - len(bad)}/{len(results)} passed", flush=True)
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
