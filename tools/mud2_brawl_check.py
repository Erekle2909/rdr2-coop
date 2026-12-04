"""Verify a relay guest advances a real host's MUD2 street fight. Start before the first outdoor exchange.

The host plays the opening saloon fight. This tool moves one guest bot into punching range,
then sends ordinary unarmed hit packets and checks the native script's transition from stage 1 or 6.
It leaves replay, story progression, host input and the game's mission globals to the player.
"""
import argparse
import json
from pathlib import Path
import time

from bots_live import Bot
import rdr2_mcp as bridge


def read_fight():
    result = bridge.call("GET", "/mission/story", timeout=5)
    if not result.get("ok"):
        raise RuntimeError(result.get("error", "Story reader unavailable"))
    return result.get("tommy") or {}


def crossed(start, state, guest, sequences):
    receipt = state.get("lastPunch") or {}
    # Stage 2 can last only a frame if Arthur already stands inside the grapple volume.
    later = range(2, 6) if start["stage"] == 1 else range(7, 16)
    return (state.get("thread") == start["thread"] and state.get("actor") == start["actor"]
            and state.get("worldId") == start["worldId"] and state.get("dead") is False
            and state.get("stage") in later and state.get("crossings", 0) > start["crossings"]
            and receipt.get("guest") == guest and receipt.get("stage") == start["stage"]
            and receipt.get("sequence") in sequences and receipt.get("before", 0) > 50
            and 0 < receipt.get("after", 0) <= 50)


def run(bot, seconds, evidence):
    joined = bot.wait_for("joined", 15)
    if not joined or not joined["id"] or joined["id"] == joined["host"]:
        raise RuntimeError("Guest did not join a running game host")
    guest = joined["id"]
    evidence["guest"] = guest
    bot.send({"cmd": "follow", "dist": 1})
    deadline = time.monotonic() + seconds
    start = None
    sequences = set()
    while time.monotonic() < deadline:
        state = read_fight()
        if start is None:
            if state.get("stage") not in (1, 6) or not state.get("worldId") or state.get("health", 0) <= 50:
                time.sleep(0.3)
                continue
            start = evidence["before"] = state
            deadline = min(deadline, time.monotonic() + 45)
        evidence["lastState"] = state
        if crossed(start, state, guest, sequences):
            return
        if (state.get("thread"), state.get("actor"), state.get("worldId")) != (start["thread"], start["actor"], start["worldId"]):
            raise RuntimeError("The mission thread or target changed before a guest hit could be attributed")
        if state["stage"] != start["stage"]:
            raise RuntimeError("The game progressed without a matching guest threshold hit")
        entity = state["worldId"]
        mark = len(bot.events)
        bot.send({"cmd": "world", "max": 192})
        world = bot.wait_for("world", 3, since=mark) or {}
        target = next((npc for npc in world.get("npcs", []) if npc["id"] == entity
                       and int(npc["model"], 16) == state["model"]), None)
        if target and "Protected" in target["flags"]:
            raise RuntimeError("The guest sees the script's fight target as protected")
        if not target or target["dist"] > 2.5:
            x, y, z = state["position"]
            bot.send(dict(cmd="move", x=x, y=y, z=z, speed=8))
        elif state["health"] > 50:
            mark = len(bot.events)
            bot.send({"cmd": "punch", "target": str(entity), "damage": 20, "head": True})
            punch = bot.wait_for("punch", 1, since=mark)
            if punch and punch["entity"] == entity and punch["owner"] == joined["host"]:
                sequences.add(punch["sequence"])
                evidence["punches"].append(punch)
        time.sleep(0.25)
    raise RuntimeError("No attributable guest punch advanced the native fight before the deadline")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--wait", type=int, default=900, help="seconds to wait for Tommy's street fight")
    args = parser.parse_args()
    out = Path(bridge.REPO, ".ingame", time.strftime("%Y%m%d-%H%M%S") + "-mud2-brawl")
    out.mkdir(parents=True, exist_ok=False)
    evidence = {"passed": False, "punches": []}
    bot = None
    try:
        if not bridge.call("GET", "/ping", timeout=4).get("ok"):
            raise RuntimeError("The local development bridge is unavailable")
        bot = Bot("BrawlGuest", log_dir=str(out))
        run(bot, args.wait, evidence)
        evidence["passed"] = True
    except (OSError, RuntimeError) as exc:
        evidence["error"] = str(exc)
    finally:
        if bot is not None:
            bot.quit()
        (out / "result.json").write_text(json.dumps(evidence, indent=2), encoding="utf-8")
    print("PASS" if evidence["passed"] else "FAIL", evidence.get("error", "guest punch advanced Tommy's street fight"), out)
    return 0 if evidence["passed"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
