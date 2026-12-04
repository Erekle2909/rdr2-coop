"""In-game checks for two scene fixes, against the running game as host with one live bot guest (no ini change):

  stand-in:  the bot's stand-in is hidden as a cutscene could hide it: shown again within a few seconds
  pause:     the bot's pause words pause our game while nothing is on; during a screen fade they don't

    python tools/scene_check.py [--no-deploy]
"""
import argparse
import os
import sys
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import rdr2_mcp as b  # noqa: E402
from bots_live import Bot  # noqa: E402

results = []


def check(name, ok, detail=""):
    results.append((name, bool(ok), detail))
    print(("PASS " if ok else "FAIL ") + name + (f": {detail}" if detail else ""), flush=True)


class Log:
    def __init__(self):
        self.pos = os.path.getsize(b.MOD_LOG)

    def new(self):
        with open(b.MOD_LOG, "rb") as f:
            f.seek(self.pos)
            data = f.read().decode("utf-8", "replace")
        return data

    def wait(self, text, secs):
        end = time.time() + secs
        while time.time() < end:
            if text in self.new():
                return True
            time.sleep(0.25)
        return False


def pause_words(bot, secs):
    end = time.time() + secs
    while time.time() < end:
        bot.send({"cmd": "notice", "kind": "Pause", "text": "1"})
        time.sleep(0.8)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--no-deploy", action="store_true")
    a = ap.parse_args()
    import ingame
    ingame.build_bot()
    if a.no_deploy:
        b.bridge_on()
        ready = b.wait_ready(30)
    else:
        ready = b.deploy()
    check("bridge answers", ready.get("ok"), str(ready)[:200])
    if not ready.get("ok"):
        return 1
    bot = Bot("SceneBot")
    try:
        check("bot joined", bot.wait_for("joined", 25))
        time.sleep(8)   # its stand-in appears next to us

        log = Log()
        r = b.call("POST", "/world/hide-standins")
        check("stand-in hidden by the test", r.get("hidden", 0) >= 1, str(r))
        check("stand-in shown again by itself", log.wait("SceneBot's stand-in was out of sight", 6))

        log = Log()
        pause_words(bot, 3)
        check("bot's pause pauses us outside scenes", log.wait("SceneBot paused the game, ours pauses too", 2))
        bot.send({"cmd": "notice", "kind": "Pause", "text": "0"})
        check("bot's pause over: ours runs again", log.wait("ours runs again", 4))
        time.sleep(1)

        log = Log()
        b.call("POST", "/world/fade", {"out": "1"})
        time.sleep(1.5)
        pause_words(bot, 4)
        held = "SceneBot paused the game, ours pauses too" in log.new()
        bot.send({"cmd": "notice", "kind": "Pause", "text": "0"})
        b.call("POST", "/world/fade", {"out": "0"})
        check("no pause during a screen fade", not held, "the time scale was held at 0" if held else "")
        time.sleep(2)
    finally:
        bot.quit()
    fails = [n for n, ok, _ in results if not ok]
    print(f"{len(results) - len(fails)}/{len(results)} passed" + (f"; failed: {', '.join(fails)}" if fails else ""))
    return 1 if fails else 0


if __name__ == "__main__":
    sys.exit(main())
