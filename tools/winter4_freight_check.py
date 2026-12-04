"""Verify a guest's final hit advances winter4's two freight-car guards on an active Story host.

Run during the moving-train gunfight. Leave one of Guard02 and Guard07 alive and stay nearby.
The checker uses the ordinary guest hit channel and reads the native mission bit and both guard handles.
"""
import argparse
from contextlib import ExitStack
import json
import math
from pathlib import Path
import queue
import time

from bots_live import server_args
import rdr2_mcp as bridge
from test_bot_control import Bot


def read_guards():
    story = bridge.call("GET", "/mission/story", timeout=5)
    if not story.get("ok") or story.get("failScreen"):
        raise RuntimeError("The Story reader is unavailable or the host reached a failure screen")
    return story.get("freightGuards") or {}


def last_guard(state):
    guards = state.get("guards", [])
    if not state.get("thread") or state.get("cleared") is not False or {g["slot"] for g in guards} != {19, 24}:
        return None
    alive = [g for g in guards if not g["dead"]]
    return alive[0] if len(alive) == 1 and alive[0]["worldId"] else None


def native_target(start, current):
    target = last_guard(start)
    if not target or current.get("thread") != start["thread"]:
        return None
    return next((g for g in current.get("guards", [])
                 if all(g[k] == target[k] for k in ("slot", "actor", "worldId", "model"))), None)


def run(bot, wait, evidence):
    if bot.id == bot.host or not bot.host:
        raise RuntimeError("A running game host is required")
    net = bridge.call("GET", "/net", timeout=5)
    if net.get("myId") != bot.host or net.get("hostId") != bot.host:
        raise RuntimeError("The local Story game must own the bot's relay session")
    if not bot.ask("follow", owner=bot.host)["ok"]:
        raise RuntimeError("The guest could not follow the Story host")
    evidence.update(host=bot.host, guest=bot.id)
    deadline = time.monotonic() + wait
    while time.monotonic() < deadline:
        start = read_guards()
        target = last_guard(start)
        if target:
            args = dict(owner=bot.host, ped=target["worldId"])
            before = bot.ask("ped", **args)
            guest = bot.ask("state", player=bot.id)
            if (before.get("ok") and not before["dead"] and guest.get("position")
                    and math.dist(before["position"], guest["position"]) <= 30):
                break
        time.sleep(0.2)
    else:
        raise RuntimeError("The guest never saw a single surviving freight-car guard within 30 m")
    evidence.update(before=start, guestBefore=before)
    evidence["shots"] = []
    next_shot = 0
    deadline = time.monotonic() + 8
    while time.monotonic() < deadline:
        current = read_guards()
        observed = native_target(start, current)
        if observed is None:
            raise RuntimeError("The native mission thread or targeted guard changed")
        view = bot.ask("ped", **args)
        evidence.update(after=current, guestAfter=view)
        if (evidence["shots"] and current["cleared"] and observed["dead"] and view.get("dead")
                and view.get("confirmedKills") == before["confirmedKills"] + 1):
            return
        if not current["cleared"] and not observed["dead"] and view.get("ok") and not view["dead"] and time.monotonic() >= next_shot:
            guest = bot.ask("state", player=bot.id)
            if not guest.get("position") or math.dist(view["position"], guest["position"]) > 30:
                raise RuntimeError("Guest moved out of range of the freight-car guard")
            shot = bot.ask("shoot", damage=40, **args)
            if not shot["ok"]:
                raise RuntimeError(shot.get("error", "Guest shot was rejected"))
            evidence["shots"].append(shot)
            next_shot = time.monotonic() + 0.6
        time.sleep(0.1)
    raise RuntimeError("The host's guard-clear bit and a matching guest kill receipt were not observed")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--wait", type=int, default=600)
    args = parser.parse_args()
    out = Path(bridge.REPO, ".ingame", time.strftime("%Y%m%d-%H%M%S") + "-winter4-freight")
    out.mkdir(parents=True, exist_ok=False)
    evidence = {"passed": False}
    try:
        with ExitStack() as stack:
            _, port, password = server_args()
            bot = Bot(stack, port, password, "partner", "FreightGuest", seconds=args.wait + 25)
            run(bot, args.wait, evidence)
            evidence["passed"] = True
    except (AssertionError, OSError, RuntimeError, queue.Empty) as exc:
        evidence["error"] = str(exc) or type(exc).__name__
    (out / "result.json").write_text(json.dumps(evidence, indent=2), encoding="utf-8")
    print("PASS" if evidence["passed"] else "FAIL", evidence.get("error", ""), out)
    return 0 if evidence["passed"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
