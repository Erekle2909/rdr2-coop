"""Dev bridge smoke test, no keyboard: hot-reload the mod, spawn three hostile lawmen, have our player shoot them,
read /nearby and /watchdog, and take screenshots.

    python tools/devbridge_smoke.py [--no-deploy] [--keep-on]

Needs RDR2 in Story Mode with the mod. Artifacts go to .ingame/<time>-devbridge/. Exit code 0 when every check passes.
"""
import argparse
import json
import os
import sys
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import rdr2_mcp as b  # noqa: E402


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--no-deploy", action="store_true", help="use the mod already in the game (bridge turned on by flag file)")
    ap.add_argument("--keep-on", action="store_true", help="leave the bridge on afterwards")
    ap.add_argument("--fight-secs", type=float, default=45)
    a = ap.parse_args()

    out = os.path.join(b.REPO, ".ingame", time.strftime("%Y%m%d-%H%M%S") + "-devbridge")
    os.makedirs(out, exist_ok=True)
    results = []

    def save(name, data):
        with open(os.path.join(out, name + ".json"), "w", encoding="utf-8") as f:
            json.dump(data, f, indent=1)
        return data

    def check(name, ok, detail=""):
        results.append((name, bool(ok), detail))
        print(("PASS " if ok else "FAIL ") + name + (f": {detail}" if detail else ""), flush=True)

    def shot(name):
        try:
            b.shot(os.path.join(out, name + ".png"))
        except BaseException as e:  # noqa: BLE001 (winshot raises SystemExit)
            print(f"screenshot {name} failed: {e}")

    if a.no_deploy:
        b.bridge_on()
        ready = b.wait_ready(30)
    else:
        ready = b.deploy()
    check("bridge answers", ready.get("ok"), json.dumps(ready))
    if not ready.get("ok"):
        return 1

    save("state-before", b.call("GET", "/state"))
    b.call("POST", "/world/clear")
    b.call("POST", "/watchdog", {"reset": "1"})
    env = save("env", b.call("POST", "/world/env", {"godmode": "1", "heal": "1", "hour": "13", "weather": "SUNNY"}))
    check("env set (god mode, noon, sun)", env.get("ok"), env.get("error", ""))

    spawned = []
    for attempt in range(4):   # the model may need a moment to stream in
        r = b.call("POST", "/world/spawn", {"kind": "lawman", "count": 3, "dist": 18, "hostile": 1, "accuracy": 10})
        if r.get("ok"):
            spawned = r.get("spawned", [])
            break
        time.sleep(1)
    save("spawn", r)
    check("3 hostile lawmen spawned", len(spawned) == 3, json.dumps(r))
    if not spawned:
        return finish(results, out, a)

    time.sleep(1.5)
    shot("01-spawned")
    near = save("nearby-start", b.call("GET", "/nearby", {"radius": 60, "limit": 80}))
    seen = {e["handle"]: e for e in near.get("entities", [])}
    check("/nearby lists them", all(h in seen for h in spawned), f"{sum(h in seen for h in spawned)}/3 listed")

    fight = save("combat", b.call("POST", "/act/combat", {"action": "hostiles", "ms": int(a.fight_secs * 1000), "weapon": "WEAPON_REVOLVER_CATTLEMAN"}))
    check("player told to fight", fight.get("ok"), fight.get("error", ""))

    deadline = time.time() + a.fight_secs
    dead = set()
    i = 0
    while time.time() < deadline:
        time.sleep(2)
        i += 1
        near = b.call("GET", "/nearby", {"radius": 120, "limit": 120})
        by = {e["handle"]: e for e in near.get("entities", [])}
        dead = {h for h in spawned if h not in by or by[h].get("dead")}
        if i % 3 == 1:
            shot(f"02-fight-{i:02d}")
        if len(dead) == len(spawned):
            break
    save("nearby-end", near)
    check("all three lawmen down", len(dead) == len(spawned), f"{len(dead)}/{len(spawned)} dead")
    shot("03-after")

    wd = save("watchdog", b.call("GET", "/watchdog"))
    check("watchdog clean", wd.get("ok") and wd.get("total", 1) == 0, json.dumps(wd.get("violations", [])))
    state = save("state-after", b.call("GET", "/state"))
    check("player alive", state.get("player") and not state["player"].get("dead"), json.dumps(state.get("player")))
    save("log", b.call("GET", "/log", {"max": 200}))
    return finish(results, out, a)


def finish(results, out, a):
    b.call("POST", "/act/combat", {"action": "stop"})
    b.call("POST", "/world/clear")
    b.call("POST", "/world/env", {"godmode": "0", "clearWanted": "1"})   # shooting lawmen is a crime: no bounty left behind
    if results and results[0][1]:   # the bridge answered: the cleanup must have taken
        after = b.call("GET", "/state").get("player") or {}
        ok = after.get("wantedScore") == 0 and after.get("bounty") == 0 and not after.get("godmode") and not after.get("dead")
        results.append(("cleanup: no wanted level, no bounty, god mode off, alive", ok, json.dumps(after)))
        print(("PASS " if ok else "FAIL ") + results[-1][0], flush=True)
    if not a.keep_on:
        b.bridge_off()
    failed = [r for r in results if not r[1]]
    with open(os.path.join(out, "report.txt"), "w", encoding="utf-8") as f:
        for name, ok, detail in results:
            f.write(("PASS " if ok else "FAIL ") + name + (f": {detail}" if detail else "") + "\n")
    print(f"{len(results) - len(failed)}/{len(results)} checks passed; artifacts in {out}")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
