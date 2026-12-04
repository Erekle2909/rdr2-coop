"""Check hunting1's rabbit step with one guest bot on the local game host.

Run with the development bridge and matching FakePlayer build. Use --replay on an
idle Story host to drive the two rides and the stable tutorial. Without --replay,
join a mission already in progress and wait for the native rabbit objective.
"""
import argparse
import json
from pathlib import Path
import time

import rdr2_mcp as bridge
from bots_live import Bot
from hunting_replay import call, drive_to_rabbits


def wait(read, condition, seconds, description):
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        value = read()
        if condition(value):
            return value
        time.sleep(0.35)
    raise RuntimeError("Timed out waiting for " + description)


def rabbit_state():
    reply = bridge.call("GET", "/mission/story", timeout=5)
    if not reply.get("ok"):
        raise RuntimeError(reply.get("error", "Story reader unavailable"))
    return reply.get("huntingRabbit") or {}


def slot_state(state, slot):
    return next((r for r in state.get("rabbits", []) if r["slot"] == slot), {})


def run(bot, seconds, evidence):
    bot.send({"cmd": "follow", "dist": 3})
    start = wait(rabbit_state, lambda s: s.get("stage") in (1, 2) and s.get("horse")
                 and any(r["worldId"] and not r["dead"] for r in s["rabbits"]),
                 seconds, "hunting1 to offer a live mission rabbit")
    evidence["before"] = start
    # Work only with targets the guest actually received from the host.
    def nearest_received():
        mark = len(bot.events)
        bot.send({"cmd": "world", "max": 192})
        world = bot.wait_for("world", 3, since=mark) or {}
        sent = {e["id"]: e["dist"] for e in world.get("npcs", [])}
        targets = [r for r in rabbit_state().get("rabbits", []) if not r["dead"] and r["worldId"] in sent]
        return min(targets, key=lambda r: sent[r["worldId"]], default=None)

    target = wait(nearest_received, bool, 15, "the guest to receive a live mission rabbit's world ID")
    slot, entity = target["slot"], target["worldId"]
    evidence.update(slot=slot, worldId=entity)
    mark = len(bot.events)
    bot.send({"cmd": "shoot", "target": str(entity), "damage": 1000})
    shot = bot.wait_for("shot", 5, pred=lambda e: e.get("entity") == entity, since=mark)
    if not shot:
        raise RuntimeError("Guest did not shoot the selected mission entity")
    evidence["shot"] = shot
    killed = wait(rabbit_state, lambda s: s.get("stage") == 3 and slot_state(s, slot).get("dead"),
                  20, "the host to show this rabbit dead and request pickup")
    evidence["afterShot"] = killed
    horse = killed.get("horse")
    if not horse:
        raise RuntimeError("Mission horse unavailable at the stow step")
    mark = len(bot.events)
    bot.send(dict(cmd="move", x=horse[0], y=horse[1], z=horse[2], speed=12))
    if not bot.wait_for("arrived", 40, since=mark):
        raise RuntimeError("Guest did not reach the mission horse")
    before_stow = rabbit_state()
    if before_stow.get("stage") != 3 or slot_state(before_stow, slot).get("stowed") is not False:
        raise RuntimeError("The rabbit step changed before the guest's stow request")
    evidence["beforeStow"] = before_stow
    bot.send({"cmd": "notice", "kind": "HorseStow", "to": shot["owner"], "text": f"stow 1 DFB55C81 2 {entity}"})
    evidence["afterStow"] = wait(rabbit_state, lambda s: s.get("stage") == 5 and slot_state(s, slot).get("stowed"),
                                 16, "the exact rabbit in the horse's native cargo and stage 3 to advance to 5")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--wait", type=int, default=1800, help="seconds to wait for the rabbit stage")
    parser.add_argument("--replay", action="store_true", help="start and drive a completed hunting1 Story replay, then restore free roam")
    parser.add_argument("--skip-rides", action="store_true", help="stage the rabbit test with the game's offered Skip Checkpoint button for the two rides (English UI and dxcam)")
    args = parser.parse_args()
    if args.skip_rides and not args.replay:
        parser.error("--skip-rides needs --replay")
    out = Path(bridge.REPO, ".ingame", time.strftime("%Y%m%d-%H%M%S") + "-guest-stow")
    out.mkdir(parents=True, exist_ok=False)
    evidence = {"passed": False}
    bot = None
    finished = None
    try:
        call("GET", "/ping")
        if args.replay:
            from story_sweeper import backup_saves
            state, story = call("GET", "/state"), call("GET", "/mission/story")
            if (state["session"]["role"] != "host" or state["session"]["players"] != 1 or story["running"]
                    or story["failScreen"] or state["screen"]["cutscene"] or state["screen"]["loading"]
                    or not state["player"]["control"] or state["player"]["down"] or state["player"]["dead"]):
                raise RuntimeError("An idle solo Story host is required")
            if not any(m["name"] == "hunting1" and m["replayable"] for m in story["missions"]):
                raise RuntimeError("This save has no completed hunting1 replay")
            evidence["saveBackups"] = len(backup_saves(out))
        bot = Bot("RabbitGuest", log_dir=str(out))
        if not bot.wait_for("joined", 18):
            raise RuntimeError("RabbitGuest did not join the host")
        if args.replay:
            bot.send({"cmd": "follow", "dist": 3})
            call("POST", "/mission/replay", {"name": "hunting1"})
            finished = story["finished"]
            drive_to_rabbits(out, args.wait, skip_with=bot if args.skip_rides else None)
        run(bot, 30 if args.replay else args.wait, evidence)
        evidence["passed"] = True
    except (OSError, RuntimeError) as exc:
        evidence["error"] = str(exc)
    finally:
        if bot is not None:
            bot.quit()
        if finished is not None:
            from mud3_scene_check import stop_replay
            try:
                stop_replay(finished, "hunting1")
                evidence["returnedToStory"] = True
            except (OSError, RuntimeError) as exc:
                evidence.update(passed=False, returnedToStory=False, cleanupError=str(exc))
        (out / "result.json").write_text(json.dumps(evidence, indent=2), encoding="utf-8")
    print("PASS" if evidence["passed"] else "FAIL",
          evidence.get("error") or evidence.get("cleanupError") or "guest stow advanced hunting1", out)
    return 0 if evidence["passed"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
