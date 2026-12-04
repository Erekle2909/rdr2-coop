"""Drive the host from hunting1's native replay intro to the guest rabbit objective."""
import json
import math
import time

import rdr2_mcp as bridge


# The completed Story replay's mounted route. Hosea can take scripted shortcuts
# along the second ride, so resume from the nearest point after each transition.
VALENTINE = [
    (-114, -16, 97), (-46, 31, 93), (-68, 114, 91), (-92, 191, 97),
    (-104, 272, 104), (-134, 352, 101), (-158, 430, 95), (-222, 481, 97),
    (-271, 549, 101), (-298, 625, 111), (-315, 705, 116), (-345, 780, 116),
    (-368.2, 787.2, 115.0),
]
CLEARING = [
    (-353, 792, 116), (-318, 863, 118), (-242, 894, 129), (-210, 973, 140),
    (-145, 1023, 148), (-70, 1054, 163), (-6, 1100, 173), (81, 1092, 180),
    (161, 1116, 176), (667, 1410, 182), (754, 1387, 169), (1232, 1226, 154),
    (1306, 1194, 152), (1654, 1154, 222), (1730, 1192, 219), (1809, 1207, 217),
    (1845, 1283, 206), (1804, 1270, 194),
]
CAMP = (1776.4, 1248.1, 191.2)
RABBITS = (1709.959, 1264.478, 173.585)


def call(method, path, params=None):
    reply = bridge.call(method, path, params, timeout=6)
    if not reply.get("ok"):
        raise RuntimeError(f"{path}: {reply.get('error', 'unavailable')}")
    return reply


def next_ride_point(pos, route, index):
    closest = min(range(index, len(route)), key=lambda i: math.dist(pos, route[i]))
    if closest > index and math.dist(pos, route[closest]) < 25:
        index = closest
    if index + 1 < len(route) and math.dist(pos, route[index]) < 13:
        index += 1
    return index


def drive_to_rabbits(out, seconds):
    began = time.monotonic()
    checkpoint = None
    last_progress = began
    last_signature = None
    last_action = -100
    last_request = None
    previous_position = None
    ride_index = 0
    stable_tries = 0
    active = False
    with (out / "host-route.jsonl").open("w", encoding="utf-8", buffering=1) as log:
        def record(**fields):
            log.write(json.dumps({"seconds": round(time.monotonic() - began, 2), **fields}) + "\n")

        def send(label, path, params, interval=4):
            nonlocal last_request, last_action
            now = time.monotonic()
            if last_request == label and now - last_action < interval:
                return False
            call("POST", path, params)
            last_request, last_action = label, now
            record(action=label, params=params)
            return True

        def move(label, point, speed=2.6, stop=.8):
            send(label, "/act/move", dict(x=point[0], y=point[1], z=point[2], speed=speed, stopRange=stop), 6)

        def prompt(control, ms, label):
            return send(label, "/act/prompt", dict(control=control, group=2, ms=ms), 2.4)

        while time.monotonic() - began < seconds:
            state = call("GET", "/state")
            story = call("GET", "/mission/story")
            if story["failScreen"] or (story.get("replay") or {}).get("state") == "failed":
                raise RuntimeError(f"Native hunting replay failed at {last_signature}: {story.get('replay')}")
            if story["running"] != "hunting1":
                if active or story["running"] or time.monotonic() - began > 100:
                    raise RuntimeError(f"Expected hunting1, found {story['running']} after {last_signature}")
                time.sleep(1)
                continue
            active = True
            native = story.get("huntingRabbit") or {}
            player, screen, mission = state["player"], state["screen"], state["mission"]
            cp = mission["checkpoint"]
            task, shop = native.get("task"), native.get("stableTask")
            signature = (cp, task, shop, native.get("stage"), screen["cutsceneName"])
            if cp != checkpoint:
                checkpoint, ride_index, last_request = cp, 0, None
            pos = player["pos"]
            if signature != last_signature or previous_position is None or math.dist(pos, previous_position) > 12:
                last_progress, previous_position = time.monotonic(), pos
                if signature != last_signature:
                    stable_tries = 0
                last_signature = signature
                record(checkpoint=cp, task=task, stableTask=shop, rabbitStage=native.get("stage"),
                       scene=screen["cutsceneName"], pos=pos, goals=mission["objectives"], mount=player["mount"])
            if time.monotonic() - last_progress > 105:
                raise RuntimeError(f"Hunting replay stopped advancing at {signature}, position {pos}, last action {last_request}")
            if screen["cutscene"] or screen["fadingOut"] or screen["fadedOut"] or screen["loading"]:
                time.sleep(1)
                continue
            if cp == 2 and shop is not None:
                # The stock stable tutorial gates the horse disposition, purchase,
                # and exit. Only send a menu input when that exact step is active.
                if native.get("keyboardOpen") and shop == 3:
                    if last_request != "horse name" or time.monotonic() - last_action > 7:
                        import ingame
                        ingame.press("q")
                        ingame.press("enter")
                        last_request, last_action = "horse name", time.monotonic()
                        record(action=last_request)
                elif shop == 2:
                    prompt("INPUT_GAME_MENU_EXTRA_OPTION", 1200, "resolve the Shire prompt")
                elif shop == 3:
                    if time.monotonic() - last_action >= 3:
                        key = "INPUT_GAME_MENU_DOWN" if stable_tries % 5 == 4 else "INPUT_GAME_MENU_ACCEPT"
                        if prompt(key, 110 if key.endswith("DOWN") else 900, "select horse"):
                            stable_tries += 1
                elif shop in (4, 5):
                    prompt("INPUT_GAME_MENU_CANCEL", 230, "leave the stable")
            elif not player["control"] or task is None:
                pass
            elif cp == 0 and task in (0, 1, 2, 3, 4):
                source = "saddleHorse" if task <= 2 else "horse"
                horse = native.get(source)
                if horse and math.dist(pos, horse) > (2.2 if task <= 2 else 1.1):
                    move("approach " + source, horse, speed=1.4, stop=.45)
                elif horse and (last_request != "saddle " + source or time.monotonic() - last_action > 3):
                    call("POST", "/act/interact", dict(action="face", target=native[source + "Handle"]))
                    call("POST", "/act/prompt", dict(control="INPUT_CONTEXT_LT", ms=2800))
                    if task in (2, 4):
                        call("POST", "/act/prompt", dict(control="INPUT_SADDLE_TRANSFER", ms=1600))
                    last_request, last_action = "saddle " + source, time.monotonic()
                    record(action=last_request, task=task)
            elif cp in (0, 1, 3) and not player["mount"] and native.get("horse") and (cp != 0 or task in (5, 51)):
                if math.dist(pos, native["horse"]) > 3:
                    move("approach mount", native["horse"], stop=1)
                else:
                    send("mount mission horse", "/act/interact", dict(action="mount", target=native["horseHandle"]), 8)
            elif cp in (1, 3) and player["mount"]:
                route = VALENTINE if cp == 1 else CLEARING
                ride_index = next_ride_point(pos, route, ride_index)
                hosea = native.get("hosea")
                if hosea and math.dist(pos, hosea) > 22:
                    move("rejoin Hosea", hosea)
                else:
                    move(f"ride {cp}.{ride_index}", route[ride_index])
            elif cp == 4:
                if player["mount"] and math.dist(pos, CAMP) > 8:
                    move("ride to camp", CAMP)
                elif player["mount"]:
                    send("dismount at camp", "/act/interact", dict(action="dismount"), 6)
                elif native.get("stage") in (1, 2) and any(
                        r["worldId"] and not r["dead"] for r in native.get("rabbits", [])):
                    record(guestHandoff=native)
                    return
                elif any(math.dist(goal, RABBITS) < 35 for goal in mission["objectives"]) or native.get("stage") in (1, 2):
                    move("enter the rabbit area", RABBITS, speed=1.6)
            time.sleep(.8)
    raise RuntimeError(f"Hunting replay timed out after {seconds}s at {last_signature}, last action {last_request}")
