"""Verify a guest's final hit advances winter4's two freight-car guards on an active Story host.

Run on an idle Story host with winter4 completed, or during its moving-train gunfight.
Replay setup uses the game's offered skips and leaves the freight checkpoint for the guest to play.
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
from mud3_scene_check import call, stop_replay
from replay_checkpoint import skip_offered_checkpoint


FREIGHT_CHECKPOINT = 7


class FreightGuest(Bot):
    # BotControl synchronously joins the relay and acknowledges each command. The native skip
    # fixture uses the live bot's down/up vocabulary; BotControl calls getting back up "revive".
    def wait_for(self, event, timeout):
        if event != "joined":
            raise ValueError(event)
        return {"id": self.id, "host": self.host}

    def send(self, command):
        action = command["cmd"]
        if action not in ("down", "up"):
            raise ValueError(action)
        reply = self.ask("down") if action == "down" else self.ask("revive", player=self.id)
        if not reply.get("ok"):
            raise RuntimeError(f"Freight guest {action} failed: {reply}")


def prepare(out, require_replay):
    from story_sweeper import backup_saves
    state, story = call("GET", "/state"), call("GET", "/mission/story")
    s, player, screen = state["session"], state["player"], state["screen"]
    if s["role"] != "host" or s["players"] != 1 or story["failScreen"]:
        raise RuntimeError("The freight check requires a solo Story host before the guest joins")
    if story["running"] == "winter4" and not require_replay:
        return None, 0
    if (story["running"] or (story.get("replay") or {}).get("launcherRunning") or not player or not player["control"]
            or player["dead"] or player["down"] or any(screen[k] for k in ("cutscene", "loading", "fadedOut"))):
        raise RuntimeError(f"Expected an idle Story host for winter4 replay; observed mission {story['running']!r}")
    if not any(m["name"] == "winter4" and m["replayable"] for m in story["missions"]):
        raise RuntimeError("The save has no completed winter4 replay")
    return story["finished"], len(backup_saves(out))


def stage_replay(bot, out, deadline, record):
    # 1491.50 winter4.func_395 registers 0 -> 1 ... -> 7 -> 8. At 7 func_802 sets up the train
    # guards and func_804 checks the pair. Guard setup starts as early as 6, before that gate.
    previous = -1
    while time.monotonic() < deadline:
        state, story = call("GET", "/state"), call("GET", "/mission/story")
        running, cp = state["mission"]["running"], state["mission"]["checkpoint"]
        if story["failScreen"] or (story.get("replay") or {}).get("state") == "failed" or running not in (None, "winter4"):
            raise RuntimeError(f"winter4 replay staging stopped: mission={running}, checkpoint={cp}, fail={story['failScreen']}")
        if running != "winter4" or story["running"] != "winter4":
            time.sleep(.3)
            continue
        if cp > FREIGHT_CHECKPOINT:
            raise RuntimeError(f"Native checkpoint {cp} is already beyond the freight gunfight")
        player, screen = state["player"], state["screen"]
        if (cp >= 0 and player and player["control"] and not player["dead"] and not player["down"]
                and not any(screen[k] for k in ("cutscene", "fadingOut", "fadedOut", "loading"))):
            if cp == FREIGHT_CHECKPOINT:
                record(stagedCheckpoint=cp)
                return
            if cp <= previous:
                raise RuntimeError(f"Native checkpoint regressed from {previous} to {cp}")
            previous = cp
            skip_offered_checkpoint(bot, "winter4", cp, cp + 1, out, record, deadline=deadline)
        else:
            time.sleep(.3)
    raise RuntimeError(f"Timed out staging freight checkpoint 7; last skip source={previous}")


def read_guards():
    state, story = call("GET", "/state"), call("GET", "/mission/story")
    cp = state["mission"]["checkpoint"]
    if (story["running"] != "winter4" or state["mission"]["running"] != "winter4" or story["failScreen"] or cp > FREIGHT_CHECKPOINT):
        raise RuntimeError(f"Freight checkpoint unavailable: running={story['running']}, checkpoint={cp}, fail={story['failScreen']}")
    if cp != FREIGHT_CHECKPOINT:
        return {}
    return story.get("freightGuards") or {}


def last_guard(state):
    guards = state.get("guards", [])
    if (not state.get("thread") or state.get("cleared") is not False or len(guards) != 2
            or {g["slot"] for g in guards} != {19, 24} or not all(g["actor"] and g["model"] for g in guards)
            or guards[0]["actor"] == guards[1]["actor"]):
        return None
    alive = [g for g in guards if not g["dead"]]
    return alive[0] if len(alive) == 1 and alive[0]["worldId"] else None


def native_target(start, current):
    target = last_guard(start)
    if not target or current.get("thread") != start["thread"]:
        return None
    return next((g for g in current.get("guards", [])
                 if all(g[k] == target[k] for k in ("slot", "actor", "worldId", "model"))), None)


def approach(bot, view, guest, now, previous):
    # The scripted train moves underneath the guest. Bound each step toward the actual replicated guard.
    at, target = guest.get("position"), view.get("position")
    if not at or not target:
        return False
    distance = math.dist(at, target)
    if distance <= 25:
        return True
    if not math.isfinite(distance) or distance > 150:
        return False
    step = min(distance - 22, 14 * max(0, min(.5, now - previous)))
    point = [a + (b - a) * step / distance for a, b in zip(at, target)]
    moved = bot.ask("move", owner=bot.host, x=point[0], y=point[1], z=point[2])
    if not moved.get("ok"):
        raise RuntimeError(f"Guest could not approach the freight guard: {moved}")
    return False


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
    first_pair = None
    next_setup_shot = 0
    previous_move = time.monotonic()
    while time.monotonic() < deadline:
        start = read_guards()
        if start.get("cleared"):
            raise RuntimeError("The freight gate cleared before a final guest hit could be measured")
        target = last_guard(start)
        guards = sorted(start.get("guards", []), key=lambda g: g["slot"])
        now = time.monotonic()
        if first_pair:
            if (start.get("thread") != first_pair[0] or
                    [(g["slot"], g["actor"], g["model"]) for g in guards] != first_pair[1] or
                    any(not g["dead"] and g["worldId"] != first_pair[2][g["slot"]] for g in guards)):
                raise RuntimeError("The freight guard identities changed during setup")
        if target:
            args = dict(owner=bot.host, ped=target["worldId"])
            before = bot.ask("ped", **args)
            guest = bot.ask("state", player=bot.id)
            if before.get("ok") and not before["dead"] and approach(bot, before, guest, now, previous_move):
                break
        elif (start.get("thread") and start.get("cleared") is False and [g["slot"] for g in guards] == [19, 24]
              and all(not g["dead"] and g["actor"] and g["worldId"] and g["model"] for g in guards)
              and guards[0]["actor"] != guards[1]["actor"] and guards[0]["worldId"] != guards[1]["worldId"]):
            if first_pair is None:
                first_pair = (start["thread"], [(g["slot"], g["actor"], g["model"]) for g in guards],
                              {g["slot"]: g["worldId"] for g in guards})
                evidence["bothAlive"] = start
            first = dict(owner=bot.host, ped=guards[0]["worldId"])
            view, guest = bot.ask("ped", **first), bot.ask("state", player=bot.id)
            if view.get("ok") and not view["dead"] and approach(bot, view, guest, now, previous_move) and now >= next_setup_shot:
                shot = bot.ask("shoot", damage=40, **first)
                if not shot.get("ok"):
                    raise RuntimeError(f"First freight guard shot refused: {shot}")
                evidence.setdefault("setupShots", []).append(dict(slot=19, **first))
                next_setup_shot = now + .6
        previous_move = now
        time.sleep(0.2)
    else:
        raise RuntimeError("The guest never saw a single surviving freight-car guard within 30 m")
    evidence.update(before=start, guestBefore=before)
    evidence["shots"] = []
    next_shot = 0
    deadline = min(deadline, time.monotonic() + 12)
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
            now = time.monotonic()
            nearby = approach(bot, view, guest, now, previous_move)
            previous_move = now
            if not nearby:
                time.sleep(.1)
                continue
            shot = bot.ask("shoot", damage=40, **args)
            if not shot["ok"]:
                raise RuntimeError(shot.get("error", "Guest shot was rejected"))
            evidence["shots"].append(shot)
            next_shot = time.monotonic() + 0.6
        time.sleep(0.1)
    raise RuntimeError("The host's guard-clear bit and a matching guest kill receipt were not observed")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--wait", type=int, default=1500, help="overall seconds available for replay setup and guest combat")
    parser.add_argument("--replay", action="store_true", help="require a completed replay on an idle host")
    args = parser.parse_args()
    if args.wait <= 0:
        parser.error("--wait must be positive")
    out = Path(bridge.REPO, ".ingame", time.strftime("%Y%m%d-%H%M%S") + "-winter4-freight")
    out.mkdir(parents=True, exist_ok=False)
    evidence = {"passed": False}
    cleanup_finished = None
    try:
        finished, evidence["saveBackups"] = prepare(out, args.replay)
        with ExitStack() as stack:
            _, port, password = server_args()
            bot = FreightGuest(stack, port, password, "partner", "FreightGuest", seconds=args.wait + 25)
            deadline = time.monotonic() + args.wait
            if finished is not None:
                net = call("GET", "/net")
                if not bot.host or bot.id == bot.host or net["myId"] != bot.host or net["hostId"] != bot.host:
                    raise RuntimeError("The guest did not join the intended Story host")
                call("POST", "/mission/replay", {"name": "winter4"})
                cleanup_finished = finished
                with (out / "host-route.jsonl").open("w", encoding="utf-8", buffering=1) as log:
                    def record(**fields):
                        log.write(json.dumps(fields) + "\n")
                    stage_replay(bot, out, deadline, record)
            run(bot, max(0, deadline - time.monotonic()), evidence)
            evidence["passed"] = True
    except (AssertionError, OSError, RuntimeError, queue.Empty) as exc:
        evidence["error"] = str(exc) or type(exc).__name__
    finally:
        if cleanup_finished is not None:
            try:
                story = call("GET", "/mission/story")
                if story["running"] not in (None, "winter4") or (story.get("replay") or {}).get("name") != "winter4":
                    raise RuntimeError("Another Story mission or replay replaced winter4 before cleanup")
                stop_replay(cleanup_finished, "winter4")
                evidence["returnedToStory"] = True
            except (OSError, RuntimeError) as exc:
                evidence.update(passed=False, returnedToStory=False, cleanupError=str(exc))
    (out / "result.json").write_text(json.dumps(evidence, indent=2), encoding="utf-8")
    print("PASS" if evidence["passed"] else "FAIL", evidence.get("error") or evidence.get("cleanupError", ""), out)
    return 0 if evidence["passed"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
