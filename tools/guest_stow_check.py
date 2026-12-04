"""Can a guest do a story mission's step? hunting1's rabbit, done by the live bot guest in the host's running game.

hunting1 asks the player to kill one of three rabbits the mission spawns, then to stow it on their horse. The mission
script checks its own rabbits: "injured" for the kill (anyone's shot counts) and "carried by the player's horse" for
the stow. A guest's shot reaches the host's real rabbit already; for the stow, the guest's copy of the rabbit put on
the host's stand-in horse now names the real rabbit (HorseStowMsg.OwnerId), and the host puts that one on its horse.

    python tools/guest_stow_check.py               # deploy the built mod, then wait for the rabbit step
    python tools/guest_stow_check.py --no-deploy   # the game already runs this build

Player: replay or play hunting1 to "Hunt a rabbit", stand near your horse, and wait: the bot (Guest1) follows you,
shoots a mission rabbit, then stows it on your horse. The tool says each step in the mod's feed. Results:
.ingame/<time>-guest-stow/ (bot.jsonl, modlog.txt, shots, result.json). The settings file is read for port and
password (for the bot) and never printed or copied.
"""
import argparse
import json
import os
import sys
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import rdr2_mcp as b  # noqa: E402

RABBIT = "a_c_rabbit_01"


def joaat(s):
    h = 0
    for c in s.lower().encode("utf-8"):
        h = (h + c) & 0xFFFFFFFF
        h = (h + (h << 10)) & 0xFFFFFFFF
        h ^= h >> 6
    h = (h + (h << 3)) & 0xFFFFFFFF
    h ^= h >> 11
    return (h + (h << 15)) & 0xFFFFFFFF


def say(text):
    b.call("POST", "/world/say", {"text": "Guest test: " + text})
    print(time.strftime("%H:%M:%S"), text, flush=True)


def shot(path):
    try:
        b.shot(path)
    except Exception as e:  # noqa: BLE001  (a screenshot is evidence, not the test)
        print("screenshot failed:", e)


def world(bot, since):
    bot.send({"cmd": "world", "max": 60})
    e = bot.wait_for("world", 5, since=since)
    return (e or {}).get("npcs") or []


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--no-deploy", action="store_true")
    ap.add_argument("--wait", type=float, default=1800, help="seconds to wait for a mission rabbit (default 30 min)")
    ap.add_argument("--range", type=float, default=80, help="shoot rabbits this close to the bot")
    ap.add_argument("--free", action="store_true", help="no mission: spawn a rabbit ahead of the player (checks the stow only)")
    a = ap.parse_args()

    out = os.path.join(b.REPO, ".ingame", time.strftime("%Y%m%d-%H%M%S") + "-guest-stow")
    os.makedirs(out, exist_ok=True)
    result = {"started": time.strftime("%Y-%m-%d %H:%M:%S"), "steps": []}

    def step(name, ok, **kw):
        result["steps"].append(dict(step=name, ok=ok, at=time.strftime("%H:%M:%S"), **kw))
        print(("PASS " if ok else "FAIL ") + name, kw, flush=True)

    if a.no_deploy:
        b.bridge_on()
        ready = b.wait_ready(60)
    else:
        ready = b.deploy()
    if not ready.get("ok"):
        print("the dev bridge is not answering:", ready)
        return 2

    from bots_live import Bot
    from playtest import ModLog
    log = ModLog(os.path.join(out, "modlog.txt"))
    log.pull()
    bot = Bot("Guest1", log_dir=out)
    try:
        if not bot.wait_for("joined", 25):
            step("bot joined", False)
            return 1
        bot.send({"cmd": "follow", "dist": 3})
        bot.send({"cmd": "weapon", "name": "weapon_rifle_varmint"})
        say("the guest follows you. Go to the rabbit step of hunting1 and stay near your horse.")
        model = joaat(RABBIT)
        deadline = time.time() + a.wait
        if a.free:
            time.sleep(3)
            r = b.call("POST", "/world/spawn", {"kind": "rabbit", "model": RABBIT, "dist": 8})
            step("spawned a rabbit (free roam)", bool(r.get("ok")), answer=r)
        else:
            # Only the mission's own rabbits count: wait until hunting1 runs (an ambient rabbit in free roam won't do).
            while time.time() < deadline and (b.call("GET", "/mission/story", timeout=5).get("running") or "") != "hunting1":
                log.pull()
                time.sleep(3)
            say("hunting1 is on. The guest looks for the mission's rabbits.")
        target = None
        # 1. The kill: the nearest living rabbit the host's world shares with us.
        while time.time() < deadline and target is None:
            n = len(bot.events)
            for e in world(bot, n):
                if int(e["model"], 16) == model and e["hp"] > 0 and e["dist"] <= a.range:
                    target = e
                    break
            log.pull()
            if target is None:
                time.sleep(2)
        if target is None:
            step("a rabbit near the guest", False)
            return 1
        step("a rabbit near the guest", True, id=target["id"], dist=target["dist"], flags=target["flags"])
        say(f"the guest shoots a rabbit ({target['dist']:.0f} m).")
        n = len(bot.events)
        bot.send({"cmd": "shoot", "target": str(target["id"]), "damage": 1000, "head": True})
        dead = False
        for _ in range(20):
            time.sleep(1)
            e = next((x for x in world(bot, len(bot.events)) if x["id"] == target["id"]), None)
            if e is None or e["hp"] == 0 or "Dead" in e["flags"]:
                dead = True
                break
        lines = log.pull()
        step("the host's rabbit died from the guest's shot", dead,
             hostLog=[x for x in lines if "guest hit" in x or "Kill" in x][-5:])
        shot(os.path.join(out, "1-killed.png"))
        if not dead:
            return 1
        time.sleep(3)   # the mission's "Pick up the rabbit" line
        # 2. The stow: what the guest's game sends when it puts its copy on the host's stand-in horse.
        say("the guest stows the rabbit on your horse.")
        bot.send({"cmd": "notice", "kind": "HorseStow", "text": f"stow 1 {model:08X} 2 {target['id']}"})
        got = []
        t0 = time.time()
        while time.time() - t0 < 15:
            time.sleep(1)
            got += [x for x in log.pull() if "horse stow" in x]
            if any("on our horse" in x for x in got):
                break
        real = any("the real one goes on our horse" in x for x in got)
        put = any("put Dead" in x and "our own" in x for x in got)
        step("the host took the real rabbit (not a new one)", real, hostLog=got[-6:])
        step("the real rabbit is on the host's horse", put, pinned=any("pinned" in x for x in got))
        time.sleep(4)
        shot(os.path.join(out, "2-stowed.png"))
        story = b.call("GET", "/mission/story", timeout=5)
        result["story"] = story
        say("done. Did the mission move on to \"Go to Hosea\"? The tool can't read objective text yet.")
        return 0 if real and put else 1
    finally:
        result["ended"] = time.strftime("%Y-%m-%d %H:%M:%S")
        with open(os.path.join(out, "result.json"), "w", encoding="utf-8") as f:
            json.dump(result, f, indent=1)
        bot.quit()
        log.pull()
        b.bridge_off()
        print("results:", out)


if __name__ == "__main__":
    sys.exit(main())
