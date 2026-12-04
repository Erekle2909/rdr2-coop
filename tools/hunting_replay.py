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
]
# After the final scripted shortcut, the completed ride rounded the north end of
# the ridge before descending its west side. Hosea can be close across the slope.
SWITCHBACK_START = len(CLEARING)
CLEARING += [
    (1844, 1254, 211), (1845, 1283, 206), (1844, 1293, 205), (1834, 1306, 204),
    (1825, 1307, 203), (1821, 1293, 201), (1812, 1274, 195), (1804, 1270, 194),
]
CAMP = (1776.4, 1248.1, 191.2)
CAMP_APPROACH = [(1796, 1269, 193), (1784, 1268, 191), (1778, 1256, 191), CAMP]
RABBITS = (1709.959, 1264.478, 173.585)
# The completed ride left Valentine by the uphill branch. The mounted road
# planner instead took the lower east road when asked to go directly to Hosea.
VALENTINE_EXIT = [
    (-357.2, 788.1, 116.5), (-351.4, 801.3, 116.3), (-347.0, 816.6, 117.1),
    (-339.4, 828.0, 117.6), (-334.4, 833.2, 117.6), (-329.0, 842.1, 117.4),
    (-323.5, 851.8, 116.8), (-317.6, 862.6, 117.9), (-310.1, 872.8, 117.9),
    (-300.9, 880.8, 119.9), (-289.1, 886.1, 120.8), (-276.6, 888.7, 121.5),
]


def call(method, path, params=None):
    reply = bridge.call(method, path, params, timeout=6)
    if not reply.get("ok"):
        raise RuntimeError(f"{path}: {reply.get('error', 'unavailable')}")
    return reply


def next_ride_point(pos, route, index, *, last_shortcut=None, arrival=13):
    end = len(route) if last_shortcut is None else max(index, last_shortcut) + 1
    closest = min(range(index, end), key=lambda i: math.dist(pos, route[i]))
    if closest > index and math.dist(pos, route[closest]) < 25:
        index = closest
    if index + 1 < len(route) and math.dist(pos, route[index]) < arrival:
        index += 1
    return index


def shire_saddle_approach(pos, horse, heading):
    if heading is None:
        # Older bridges omit the heading. hunting1.c spawns this Shire here, facing 44.95619°.
        if math.dist(horse[:2], (-113.717, -16.283)) > .25:
            raise RuntimeError("The Shire moved from its authored starting position and the bridge has no horse heading")
        heading = 44.95619
    angle = math.radians(heading)
    c, s = math.cos(angle), math.sin(angle)
    dx, dy = pos[0] - horse[0], pos[1] - horse[1]
    side, forward = c * dx + s * dy, -s * dx + c * dy
    def offset(right, ahead):
        return (horse[0] + right * c - ahead * s, horse[1] + right * s + ahead * c, horse[2])

    # On the opposite flank, walk past the nearer end before crossing to the left.
    if side > -.8:
        end = 2.5 if forward > 0 else -2.5
        return offset(1.25 if abs(forward) < 1.9 else -1.25, end)
    contact = offset(-1.02, .2)
    if math.dist(pos[:2], contact[:2]) > .32 or math.dist(pos, horse) >= 1.15:
        return contact
    return None


def stable_menu_ready(state, story):
    # shop_horse_shop_sp owns input during the sale, purchase and exit tutorial.
    # The ordinary locomotion check cannot hand that menu back to the route driver.
    native = story.get("huntingRabbit") or {}
    return (state["mission"]["checkpoint"] == 2 and story.get("running") == "hunting1"
            and not state["screen"].get("cutscene") and not state["screen"].get("fadingOut")
            and native.get("thread", 0) > 0 and native.get("stableTask") in (2, 3, 4, 5))


def focus_original_saddle():
    # The gameplay input native alone did not acquire the interaction target on PC.
    # Keep both inputs inside the game's window and release them before restoring focus.
    import winshot
    u = winshot.user32
    hwnd = winshot.find("Red Dead Redemption 2")
    previous = u.GetForegroundWindow()
    try:
        if previous != hwnd:
            winshot.raise_window(hwnd)
            time.sleep(.35)
        if u.GetForegroundWindow() != hwnd:
            raise RuntimeError("Could not focus the game for the original saddle prompt")
        u.mouse_event(8, 0, 0, 0, 0)  # right mouse down
        try:
            time.sleep(1)
            story = call("GET", "/mission/story")
            if story["running"] != "hunting1" or (story.get("huntingRabbit") or {}).get("task") != 2:
                return
            if u.GetForegroundWindow() != hwnd:
                raise RuntimeError("Game focus changed during saddle transfer")
            call("POST", "/act/prompt", dict(control="INPUT_SADDLE_TRANSFER", ms=1500))
            scan = u.MapVirtualKeyW(0x48, 0)  # default PC saddle transfer, H
            u.keybd_event(0x48, scan, 0, 0)
            try:
                time.sleep(1.6)
            finally:
                u.keybd_event(0x48, scan, 2, 0)
        finally:
            u.mouse_event(16, 0, 0, 0, 0)
    finally:
        if previous and previous != hwnd:
            winshot.raise_window(previous)


def drive_to_rabbits(out, seconds, skip_with=None, *, skip_checkpoints=(1, 3)):
    began = time.monotonic()
    checkpoint = None
    last_progress = began
    last_signature = None
    last_action = -100
    last_request = None
    previous_position = None
    moving_position = None
    moving_since = began
    recovery_until = 0
    recovery_side = 1
    ride_index = 0
    exit_index = None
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
            signature = (cp, task, shop, native.get("stage"), screen["cutsceneName"],
                         native.get("playerInsideStable"), native.get("horseInsideStable"), native.get("areaMarker"))
            if cp != checkpoint:
                checkpoint, ride_index, last_request, exit_index = cp, 0, None, None
            pos = player["pos"]
            if signature != last_signature or previous_position is None or math.dist(pos, previous_position) > 12:
                last_progress, previous_position = time.monotonic(), pos
                if signature != last_signature:
                    stable_tries = 0
                last_signature = signature
                record(checkpoint=cp, task=task, stableTask=shop, rabbitStage=native.get("stage"),
                       playerInsideStable=native.get("playerInsideStable"), horseInsideStable=native.get("horseInsideStable"),
                       areaMarker=native.get("areaMarker"),
                       scene=screen["cutsceneName"], pos=pos, goals=mission["objectives"], mount=player["mount"])
            if time.monotonic() - last_progress > 105:
                raise RuntimeError(f"Hunting replay stopped advancing at {signature}, position {pos}, last action {last_request}")
            if screen["cutscene"] or screen["fadingOut"] or screen["fadedOut"] or screen["loading"]:
                time.sleep(1)
                continue
            if skip_with is not None and cp in (1, 3) and cp in skip_checkpoints and player["control"]:
                from replay_checkpoint import skip_offered_checkpoint
                skip_offered_checkpoint(skip_with, "hunting1", cp, cp + 1, out, record, deadline=began + seconds,
                                        destination_ui=stable_menu_ready if cp == 1 else None)
                last_progress = time.monotonic()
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
            elif cp == 0 and task in (3, 4) and native.get("horse"):
                approach = shire_saddle_approach(pos, native["horse"], native.get("horseHeading"))
                if approach is not None:
                    move("approach Shire's left flank", approach, speed=1.4, stop=.14)
                elif task == 4 and (last_request != "saddle horse" or time.monotonic() - last_action > 3):
                    call("POST", "/act/interact", dict(action="face", target=native["horseHandle"]))
                    call("POST", "/act/prompt", dict(control="INPUT_CONTEXT_LT", ms=2800))
                    call("POST", "/act/prompt", dict(control="INPUT_SADDLE_TRANSFER", ms=1600))
                    last_request, last_action = "saddle horse", time.monotonic()
                    record(action=last_request, task=task, pos=pos, horse=native["horse"], horseHeading=native.get("horseHeading"))
            elif cp == 0 and task in (0, 1, 2):
                source = "saddleHorse"
                horse = native.get(source)
                if horse and math.dist(pos, horse) > 2.2:
                    move("approach " + source, horse, speed=1.4, stop=.45)
                elif horse and (last_request != "saddle " + source or time.monotonic() - last_action > 3):
                    call("POST", "/act/interact", dict(action="face", target=native[source + "Handle"]))
                    if task in (1, 2):
                        focus_original_saddle()
                    else:
                        call("POST", "/act/prompt", dict(control="INPUT_CONTEXT_LT", ms=2800))
                    last_request, last_action = "saddle " + source, time.monotonic()
                    record(action=last_request, task=task)
            elif cp == 1 and (math.dist(pos, VALENTINE[-1]) < 28 or native.get("horseInsideStable") or native.get("playerInsideStable")):
                inside, horse_inside = native.get("playerInsideStable"), native.get("horseInsideStable")
                horse = native.get("horse")
                if inside is None or horse_inside is None or not horse or not native.get("horseHandle"):
                    raise RuntimeError("Valentine entrance requires the current hunting1 HorseShop volume and mission horse")
                if player["mount"] and player["mount"] != native["horseHandle"]:
                    send("leave other mount at stable", "/act/interact", dict(action="dismount"), 5)
                elif player["mount"] and inside and horse_inside:
                    send("dismount inside Valentine stable", "/act/interact", dict(action="dismount"), 5)
                elif player["mount"] or (horse_inside and not inside):
                    move("enter Valentine stable", VALENTINE[-1], speed=1.4)
                elif not horse_inside:
                    if math.dist(pos, horse) > 3:
                        move("recover mission horse at stable", horse, speed=1.4, stop=1)
                    else:
                        send("remount Shire at stable", "/act/interact", dict(action="mount", target=native["horseHandle"]), 8)
            elif cp in (0, 1, 3) and not player["mount"] and native.get("horse") and (cp != 0 or task in (5, 51)):
                if math.dist(pos, native["horse"]) > 3:
                    move("approach mount", native["horse"], stop=1)
                else:
                    send("mount mission horse", "/act/interact", dict(action="mount", target=native["horseHandle"]), 8)
            elif cp in (1, 3) and player["mount"]:
                route = VALENTINE if cp == 1 else CLEARING
                if cp == 3 and exit_index is None:
                    nearest = min(range(len(VALENTINE_EXIT)), key=lambda i: math.dist(pos, VALENTINE_EXIT[i]))
                    if math.dist(pos, VALENTINE_EXIT[nearest]) < 8:
                        exit_index = nearest
                if cp == 3 and exit_index is not None and exit_index < len(VALENTINE_EXIT):
                    if math.dist(pos, VALENTINE_EXIT[exit_index]) <= 3:
                        exit_index += 1
                    if exit_index < len(VALENTINE_EXIT):
                        dest = VALENTINE_EXIT[exit_index]
                        gap = math.dist(pos, dest)
                        if gap > 19:
                            raise RuntimeError(f"Left the recorded Valentine turn at leg {exit_index}: rider {pos}, next point {gap:.1f} m away")
                        hosea = native.get("hosea")
                        if not hosea or player["mount"] != native.get("horseHandle"):
                            raise RuntimeError("Valentine turn requires Hosea and the rider on hunting1's tracked horse")
                        # func_1322 pauses Hosea beyond 30 m and resumes below 20.
                        # A finished short leg already stops; don't ride ahead of him.
                        if math.dist(dest, hosea) < 24 or math.dist(dest, hosea) < math.dist(pos, hosea):
                            label = f"Valentine turn {exit_index}"
                            if last_request == label and time.monotonic() - last_action > 17:
                                raise RuntimeError(f"Valentine turn leg {exit_index} did not arrive: rider {pos}, Hosea {hosea}, {gap:.1f} m left")
                            send(label, "/act/hunting-ride-leg", dict(x=dest[0], y=dest[1], z=dest[2],
                                 horse=player["mount"]), interval=math.inf)
                        time.sleep(.8)
                        continue
                    ride_index = 2  # CLEARING's next point beyond the turn, toward the northeast road.
                ride_index = next_ride_point(pos, route, ride_index, last_shortcut=SWITCHBACK_START if cp == 3 else None,
                                             arrival=7 if cp == 3 and ride_index >= SWITCHBACK_START else 13)
                hosea = native.get("hosea")
                on_switchback = cp == 3 and ride_index >= SWITCHBACK_START
                now = time.monotonic()
                if moving_position is None or math.dist(pos, moving_position) > 3:
                    moving_position, moving_since = pos, now
                if now < recovery_until:
                    pass
                elif not on_switchback and now - moving_since > 18:
                    # A tree can block a mounted movement task while Hosea waits
                    # on the road. Give the horse a short sideways approach.
                    toward = hosea or route[ride_index]
                    dx, dy = toward[0] - pos[0], toward[1] - pos[1]
                    length = max(1, math.hypot(dx, dy))
                    side = (pos[0] + recovery_side * dy / length * 10,
                            pos[1] - recovery_side * dx / length * 10, pos[2])
                    move("ride around obstacle", side)
                    moving_since, recovery_until, recovery_side = now, now + 5, -recovery_side
                elif not on_switchback and hosea and math.dist(pos, hosea) > 22:
                    move("rejoin Hosea", hosea)
                else:
                    move(f"ride {cp}.{ride_index}", route[ride_index])
            elif cp == 4:
                marker = native.get("areaMarker")
                rabbit_goal = marker is not None and math.dist(marker, RABBITS) < 1
                if player["mount"] and math.dist(pos, CAMP) > 3:
                    ride_index = next_ride_point(pos, CAMP_APPROACH, ride_index, arrival=6)
                    move(f"ride to camp {ride_index}", CAMP_APPROACH[ride_index])
                elif player["mount"]:
                    if rabbit_goal:
                        send("dismount at rabbit objective", "/act/interact", dict(action="dismount"), 6)
                elif native.get("stage") in (1, 2) and any(
                        r["worldId"] and not r["dead"] for r in native.get("rabbits", [])):
                    record(guestHandoff=native)
                    return
                elif rabbit_goal or native.get("stage") in (1, 2):
                    move("enter the rabbit area", RABBITS, speed=1.6)
            time.sleep(.8)
    raise RuntimeError(f"Hunting replay timed out after {seconds}s at {last_signature}, last action {last_request}")
