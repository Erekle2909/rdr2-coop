"""In-game checks for the beta.21 fixes, against the running game as a guest of a bot host on a local relay.

    python tools/beta21_check.py [--ini-prefix 40cb7bc49761d1e3] [--mission <script name>]

  pacing:    an owner bot with 13 people and a coach: the copies are spread over frames ("put off" line)
  down:      down + a mission-like hand-back every frame for 6 s: one "handed back" line, then a summary when up
  link:      the guest's packets dropped for 7 s (rides it out), then for 14 s (drops, says why, joins again);
             a "link: last 60 s" stats line once a minute
  mission:   (with --mission) solo, travel to a story mission's start and wait for it to run; then join as a guest:
             the guest's own mission is ended ("own missions: ended our own")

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
import threading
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


def cmd(line):
    with open(ingame.CMD_FILE, "w", encoding="utf-8") as f:
        f.write(line + "\n")
    time.sleep(1.0)


def reload_mod():
    try:
        with open(ingame.RELOAD_TRIGGER, "w", encoding="utf-8") as f:
            f.write("reload\n")
    except OSError:
        pass


def write_ini(orig, overrides):
    with open(ingame.INI, "w", encoding="utf-8", newline="") as f:
        f.write(patch_ini_text(orig.decode("utf-8", errors="replace"), overrides))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--ini-prefix", default="")
    ap.add_argument("--mission", default="")
    ap.add_argument("--replay", action="store_true", help="a mission replay already runs in the game: join and see it ended")
    ap.add_argument("--fake-mission", default="", help="a story mission name counted as running here (not really started)")
    ap.add_argument("--skip", default="", help="comma list of phases to skip: pacing,down,link")
    a = ap.parse_args()
    skip = set(x for x in a.skip.split(",") if x)

    dll = os.path.join(REPO, "tools", "bin", "Release", "FakePlayer.dll")
    with open(ingame.INI, "rb") as f:
        orig = f.read()
    orig_sha = hashlib.sha256(orig).hexdigest()
    check("ini-backup", not a.ini_prefix or orig_sha.startswith(a.ini_prefix.lower()), "sha256 " + orig_sha[:16])

    password = ingame.ini_value("Coop", "Password") or secrets.token_hex(8)
    fd, pw_path = tempfile.mkstemp(prefix="rdr2coop_b21_", suffix=".txt")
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

        def since(mark):
            return lines[mark:]

        # ---- own mission (solo first, then a guest) ----
        mission_running = None
        if a.mission:
            write_ini(orig, {("Coop", "RunServer"): "No", ("Coop", "Server"): "127.0.0.1", ("Coop", "Port"): "1",
                             ("Gameplay", "HostWorld"): "No"})
            reload_mod()
            check("solo-reload", bool(core.wait_for(r"Started script RDR2Coop\.Mod\.CoopScript", 90)))
            time.sleep(5)
            cmd("goto " + a.mission)
            if a.mission == "list":
                got = wait(r"go to mission: this save", 30)
                print(got or "no mission list", flush=True)
                return 0
            got = wait(r"go to mission: (travelling|.* is not offered)", 30)
            check("mission-travel", bool(got and "travelling" in got), got or "no go-to line")
            mission_running = wait(r"story mission running: ", 120)
            check("mission-started-solo", bool(mission_running), mission_running or "no mission started within 120 s")

        # ---- guest of the bot host ----
        host = subprocess.Popen(["dotnet", dll, "127.0.0.1", str(RELAY_PORT), password, "owner", "crowd",
                                 "--name", "Host", "--seconds", "900"],
                                cwd=REPO, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        time.sleep(1.0)
        write_ini(orig, {("Coop", "RunServer"): "No", ("Coop", "Server"): "127.0.0.1", ("Coop", "Port"): str(PROXY_PORT),
                         ("Gameplay", "HostWorld"): "No"})
        mark = len(lines)
        reload_mod()
        check("guest-reload", bool(core.wait_for(r"Started script RDR2Coop\.Mod\.CoopScript", 90)))
        joined = wait(r"joined 127\.0\.0\.1:%d" % PROXY_PORT, 60)
        check("guest-join", bool(joined), joined or "not joined in 60 s")

        if a.replay:   # a mission the player started from the pause menu's replay, before this run
            got = wait(r"own story mission running as a guest: \S+:", 20)
            check("replay-seen-as-own", bool(got), got or "no own mission seen after joining")
            if got:
                mission_running = "story mission running: " + got.split("as a guest: ", 1)[1].split(":", 1)[0]
        if (a.mission or a.replay) and mission_running:
            name = mission_running.split("story mission running: ", 1)[1].strip()
            got = wait(r"own missions: ended our own " + re.escape(name), 90)
            check("own-mission-ended", bool(got), got or "no end line in 90 s")
            gone = wait(r"story mission ended: " + re.escape(name), 30)
            check("own-mission-gone", bool(gone), gone or "the mission still runs")

        if a.fake_mission:
            # Nothing runs under this name: the guest's attempts are seen to fail, so the whole loop shows (3 tries, then left).
            mark = len(lines)
            cmd("fakemission " + a.fake_mission)
            nm = re.escape(a.fake_mission)
            got = wait(r"own story mission running as a guest: " + nm, 15)
            check("fake-mission-seen", bool(got), got or "not seen as the guest's own mission")
            got = wait(r"own missions: ended our own " + nm, 30)
            check("fake-mission-ended", bool(got), got or "no end attempt within 30 s")
            got = wait(r"own missions: %s started again here: ended again \(3 of 3\)" % nm, 40)
            check("fake-mission-retries", bool(got), got or "no third attempt")
            got = wait(r"own missions: %s keeps starting again here: left running" % nm, 20)
            check("fake-mission-capped", bool(got), got or "no cap line")
            cmd("fakemission off")
            got = wait(r"story mission ended: " + nm, 10)
            check("fake-mission-off", bool(got), got or "still counted as running")

        if "pacing" not in skip:
            got = wait(r"copies: \d+ shown; \d+ new ones put off", 40)
            check("spawn-pacing", bool(got), got or "no pacing line in 40 s")

        if "down" not in skip:
            mark = len(lines)
            cmd("down")
            cmd("handback 6")
            time.sleep(9)
            wait(r"\Zx", 1)   # read what came
            hb = [l for l in since(mark) if "controls were handed back while down" in l]
            check("down-handback-once", len(hb) == 1, f"{len(hb)} hand-back lines in 9 s")
            got = wait(r"down: our controls were handed back \d+ times", 60)
            check("down-summary", bool(got), got or "no summary when up (60 s)")

        if "link" not in skip:
            mark = len(lines)
            proxy.loss = 1.0
            time.sleep(7)
            proxy.loss = 0.0
            time.sleep(4)
            wait(r"\Zx", 1)
            drops = [l for l in since(mark) if "disconnected" in l]
            check("link-rides-7s", not drops, drops[0][-160:] if drops else "no drop")
            stats = wait(r"link: last \d+ s:", 75)
            check("link-stats", bool(stats), stats[-160:] if stats else "no stats line in 75 s")
            mark = len(lines)
            proxy.loss = 1.0
            got = wait(r"disconnected: .*nothing from", 25)
            check("link-drop-14s", bool(got), got[-220:] if got else "no drop line with detail in 25 s")
            proxy.loss = 0.0
            again = mod.wait_for(r"joined 127\.0\.0\.1:%d" % PROXY_PORT, 60, lines[mark:])
            check("link-rejoin", bool(again), again or "no rejoin in 60 s")

        wait(r"\Zx", 1)
        errs = [l for l in lines if re.search(r"(?i)exception|tick failed", l)]
        check("log-clean", not errs, errs[0][-200:] if errs else f"0 errors in {len(lines)} lines")
        with open(os.path.join(REPO, ".ingame-b21.log"), "w", encoding="utf-8") as f:
            f.write("\n".join(lines))
    finally:
        if host is not None and host.poll() is None:
            host.kill()
        if proxy is not None:
            proxy.close()
        if relay is not None and relay.poll() is None:
            relay.terminate()
            try:
                relay.wait(3)
            except subprocess.TimeoutExpired:
                relay.kill()
        if os.path.exists(pw_path):
            os.remove(pw_path)
        with open(ingame.INI, "wb") as f:
            f.write(orig)
        sha = hashlib.sha256(open(ingame.INI, "rb").read()).hexdigest()
        check("ini-restored", sha == orig_sha, "sha256 " + sha[:16])
        reload_mod()
    bad = [r for r in results if not r[1]]
    print(f"{len(results) - len(bad)} passed, {len(bad)} failed", flush=True)
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
