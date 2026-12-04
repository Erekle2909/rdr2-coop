"""Verify a relay guest advances a real host's MUD2 street fight.

Join the host before the first outdoor exchange, or use --replay on an idle Story host with the mission
completed. Replay mode takes the game's offered skips through the saloon, then leaves Arthur idle
while the guest punches Tommy. It closes the replay after the trial.
"""
import argparse
import json
from pathlib import Path
import subprocess
import time

from bots_live import Bot
import rdr2_mcp as bridge
from mud3_scene_check import call, stop_replay
from replay_checkpoint import skip_offered_checkpoint


def read_fight():
    result = bridge.call("GET", "/mission/story", timeout=5)
    if not result.get("ok"):
        raise RuntimeError(result.get("error", "Story reader unavailable"))
    return result.get("tommy") or {}


def prepare_replay(out):
    from story_sweeper import backup_saves
    state, story = call("GET", "/state"), call("GET", "/mission/story")
    session, player, screen = state["session"], state["player"], state["screen"]
    if (session["role"] != "host" or session["players"] != 1 or story["running"] or story["failScreen"]
            or (story.get("replay") or {}).get("launcherRunning") or not player or not player["control"]
            or player["dead"] or player["down"] or screen["cutscene"] or screen["loading"] or screen["fadedOut"]):
        raise RuntimeError("An idle solo Story host is required")
    if not any(m["name"] == "mudtown2" and m["replayable"] for m in story["missions"]):
        raise RuntimeError("This save has no completed mudtown2 replay")
    return story["finished"], len(backup_saves(out))


def stage_replay(bot, out, deadline, record):
    # mudtown2.c registers 0 -> 1 -> 2 -> 25. Checkpoint 2 is already the street fight.
    attempted = set()
    seen = False
    previous = None
    while time.monotonic() < deadline:
        state, story = call("GET", "/state"), call("GET", "/mission/story")
        mission, screen, player = state["mission"], state["screen"], state["player"]
        if story["failScreen"] or (story.get("replay") or {}).get("state") == "failed":
            raise RuntimeError("The replay failed outside its checkpoint setup")
        if any(name and name != "mudtown2" for name in (mission["running"], story["running"])):
            raise RuntimeError("Another mission is active")
        if mission["running"] != "mudtown2" or story["running"] != "mudtown2":
            if seen and not mission["running"] and not story["running"]:
                raise RuntimeError("The replay ended before the street fight")
            time.sleep(.3)
            continue
        seen = True
        cp = mission["checkpoint"]
        if cp != previous:
            record(checkpoint=cp)
            previous = cp
        if cp not in (-1, 0, 1, 2):
            raise RuntimeError(f"Unexpected MUD2 checkpoint {cp} before the guest's hit")
        playable = (player and player["control"] and not player["dead"] and not player["down"]
                    and not any(screen[k] for k in ("cutscene", "fadingOut", "fadedOut", "loading")))
        if playable and cp == 2:
            return
        if playable and cp in (0, 1) and cp not in attempted:
            attempted.add(cp)
            skip_offered_checkpoint(bot, "mudtown2", cp, cp + 1, out, record, deadline=deadline)
        else:
            time.sleep(.3)
    raise RuntimeError("Timed out staging the MUD2 street fight")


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


def run(bot, seconds, evidence, replay=False):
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
        if replay:
            story = call("GET", "/mission/story")
            if story["running"] != "mudtown2" or story["failScreen"]:
                raise RuntimeError("The staged MUD2 replay ended or failed before guest credit")
            state = story.get("tommy") or {}
        else:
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
    parser.add_argument("--replay", action="store_true", help="stage a completed MUD2 replay on a solo Story host")
    args = parser.parse_args()
    out = Path(bridge.REPO, ".ingame", time.strftime("%Y%m%d-%H%M%S") + "-mud2-brawl")
    out.mkdir(parents=True, exist_ok=False)
    evidence = {"passed": False, "punches": []}
    bot = None
    cleanup_finished = None
    try:
        if not bridge.call("GET", "/ping", timeout=4).get("ok"):
            raise RuntimeError("The local development bridge is unavailable")
        if args.wait <= 0:
            raise RuntimeError("--wait must be positive")
        if args.replay:
            finished, evidence["saveBackups"] = prepare_replay(out)
        bot = Bot("BrawlGuest", log_dir=str(out))
        began = time.monotonic()
        deadline = began + args.wait
        if args.replay:
            joined = bot.wait_for("joined", min(15, args.wait))
            net = call("GET", "/net")
            if (not joined or joined["id"] == joined["host"] or joined["host"] != net["myId"]
                    or net["myId"] != net["hostId"]):
                raise RuntimeError("Guest did not join the local Story host")
            bot.send({"cmd": "follow", "dist": 1})
            call("POST", "/mission/replay", {"name": "mudtown2"})
            cleanup_finished = finished
            with (out / "host-route.jsonl").open("w", encoding="utf-8", buffering=1) as route:
                def record(**fields):
                    route.write(json.dumps(dict(seconds=round(time.monotonic() - began, 2), **fields)) + "\n")

                stage_replay(bot, out, deadline, record)
        run(bot, deadline - time.monotonic(), evidence, replay=args.replay)
        evidence["passed"] = True
    except (OSError, RuntimeError, subprocess.SubprocessError) as exc:
        evidence["error"] = str(exc)
    finally:
        if bot is not None:
            bot.quit()
        if cleanup_finished is not None:
            try:
                story = call("GET", "/mission/story")
                if story["running"] not in (None, "mudtown2"):
                    raise RuntimeError("Another story mission took over before replay cleanup")
                stop_replay(cleanup_finished, "mudtown2")
                evidence["returnedToStory"] = True
            except (OSError, RuntimeError) as exc:
                evidence.update(passed=False, returnedToStory=False, cleanupError=str(exc))
        (out / "result.json").write_text(json.dumps(evidence, indent=2), encoding="utf-8")
    print("PASS" if evidence["passed"] else "FAIL", evidence.get("error") or evidence.get("cleanupError")
          or "guest punch advanced Tommy's street fight", out)
    return 0 if evidence["passed"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
