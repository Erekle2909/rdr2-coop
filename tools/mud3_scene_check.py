"""Test MUD3_INT and Retry Checkpoint on a running Story host with loopback guests.

Replay mode uses the completed mission's menu entry. Marker mode requires a
save currently offering Uncle and starts with the guest's rendezvous request.
Guests report network events. Only the host renders the scene in this test.
"""
import argparse
from contextlib import ExitStack
import ipaddress
import json
import math
from pathlib import Path
import subprocess
import tempfile
import time

import rdr2_mcp as bridge
from bots_live import server_args
from observe_mud3_guest import opening_wagon_goal, same_goals
from observe_mud3_standins import visible
from test_bot_control import Bot

UNCLE = (-99.075, -26.204, 96.044)


def call(method, path, params=None):
    value = bridge.call(method, path, params, timeout=5)
    if not value.get("ok"):
        raise RuntimeError(f"{path}: {value.get('error', 'no response')}")
    return value


def wait(check, seconds, detail):
    limit = time.monotonic() + seconds
    while time.monotonic() < limit:
        value = check()
        if value:
            return value
        time.sleep(.25)
    raise RuntimeError(detail)


def handoff_status(sample):
    """Describe the native launch conditions and the opening wagon/cast when observable."""
    if sample["mainRunning"]:
        status = sample.get("mainLocalsStatus")
        if status is None:
            return "main thread running"
        if status != "read":
            return f"main thread running, {status}"
        wagon = sample["mainWagonStatus"]
        if wagon == "valid":
            wagon = str(sample["mainWagon"]["handle"])
        pending = [str(actor["slot"]) for actor in sample["mainCast"] if not actor["setupComplete"]]
        cast = "setup pending at cast slots " + ", ".join(pending) if pending else "five cast setup flags set"
        return f"main thread running, wagon {wagon}, {cast}"
    if sample.get("gameMode", -1) != -1:
        return "native game mode is outside the Story launch path"
    if (sample.get("worldFlags", 0) & 1 or sample.get("stageFlags", 0) & (128 | 4096)
            or sample.get("flowFlags", 0) & (2048 | 4096) or sample.get("respawnRunning")):
        return "native short_update gate is active"
    if not 0 <= sample["candidateCount"] <= 15:
        return "native launch candidate count is invalid"
    if sample["candidateSlot"] < 0:
        return "MUD3 launch candidate is absent"
    if sample["flowState"] not in (1, 2):
        return f"flow state {sample['flowState']} is outside the launch states"
    if sample["candidateKind"] != 1 or sample["candidateRow"] != 6:
        return "native candidate has not resolved to the MUD3 Story row"
    if sample["flowState"] == 1:
        if sample["launchHeld"]:
            return "MUD3 story row holds launch"
        if not sample["candidateFlags"] & 1:
            return "native launch candidate is inactive"
        if not sample["candidateFlags"] & 2048:
            return "intro launch request bit is clear"
    return "sampled launch conditions passed, main thread pending"


def opening_deadline(elapsed, ready):
    if ready and elapsed <= 200:
        return "passed"
    if elapsed >= 200:
        return "missed"
    return None


def check_host_release(guests, host_id, host_pos, roster, record):
    """Measure the native host stand-ins before issuing any relay guest movement."""
    fields = ("id", "stateSeq", "heardAgeMs", "pos", "puppet", "puppetPos", "puppetDist",
              "puppetVisible", "puppetAlpha", "puppetFrozen", "puppetDead", "sceneStaged")
    previous = {row["id"]: row.get("stateSeq") for row in roster()}
    targets = {}

    def measure():
        rows = {p["id"]: p for p in roster()}
        peers = []
        for guest in guests:
            p = rows.get(guest.id, {})
            if not (p.get("hasState") and isinstance(p.get("stateSeq"), int) and p.get("puppet", 0) > 0
                    and 0 <= p.get("heardAgeMs", -1) <= 1000 and all(p.get(k) is not None for k in fields)
                    and all(len(p[k]) == 3 and all(math.isfinite(n) for n in p[k]) for k in ("pos", "puppetPos"))
                    and math.isfinite(p["puppetDist"]) and p["puppetDist"] >= 0):
                return None
            if p["stateSeq"] == previous.setdefault(guest.id, p["stateSeq"]):
                return None
            peer = {key: p[key] for key in fields}
            peer["grouped"] = (visible(p) and p["puppetFrozen"] is False and p["sceneStaged"] is False
                               and p["puppetDist"] <= 15)
            peers.append(peer)
        return dict(peers=peers, grouped=all(p["grouped"] for p in peers))

    before = wait(measure, 6, "No fresh post-intro host observation for every relay guest before movement")
    record(hostStandInRelease=dict(phase="beforeBotMove", **before))
    if before["grouped"]:
        return
    previous.update({p["id"]: p["stateSeq"] for p in before["peers"]})
    for index, (g, peer) in enumerate(zip(guests, before["peers"])):
        if not peer["grouped"]:
            x, y, z = host_pos
            target = (x + 2 + index, y + 3, z)
            if not g.ask("move", owner=host_id, x=target[0], y=target[1], z=target[2]).get("ok"):
                raise RuntimeError(f"Relay guest {g.id} rejected the grouping move")
            targets[g.id] = target

    def assisted():
        sample = measure()
        if sample and sample["grouped"] and all(math.dist(p["pos"], targets[p["id"]]) <= 1
                for p in sample["peers"] if p["id"] in targets):
            return sample

    record(hostStandInRelease=dict(phase="botMoveIssued", targets=targets))
    after = wait(assisted, 12, "Host stand-ins failed to group after the relay guests' movement")
    record(hostStandInRelease=dict(phase="afterBotMove", assistedGuests=list(targets), **after))


def stop_replay(finished, mission="mudtown3"):
    def exit_if_needed():
        story = call("GET", "/mission/story")
        if story["failScreen"]:
            call("POST", "/mission/cancel")
        elif story["running"] == mission:
            state = call("GET", "/state")
            if not state["screen"]["cutscene"] and not state["player"]["dead"] and not state["player"]["down"]:
                call("POST", "/mission/fail")
        elif story["running"] is None:
            state = call("GET", "/state")
            return (not (story.get("replay") or {}).get("launcherRunning")
                    and story["finished"] == finished and state["session"]["players"] == 1
                    and not state["screen"]["fadedOut"] and not state["screen"]["loading"])
        return False

    wait(exit_if_needed, 180, "Original free roam and finished mission count did not return")


def marker_idle(sample):
    # mudtown3_intro waits for Wake in state 3; states 4–10 can still request or finish a handoff.
    return (sample["gameMode"] == -1 and not sample["mainRunning"] and sample["flowState"] in (0, 1)
            and 0 <= sample["candidateCount"] <= 15
            and (not sample["introRunning"] or sample.get("introState") in (0, 1, 2, 3))
            and not (sample.get("candidateFlags", 0) & 2048))


def walk_focused_game(process_id):
    import ctypes
    from ctypes import wintypes
    import winshot

    u = winshot.user32
    hwnd = winshot.find("Red Dead Redemption 2")
    pid = wintypes.DWORD()
    u.GetWindowThreadProcessId.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.DWORD)]
    u.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
    if pid.value != process_id or u.GetForegroundWindow() != hwnd:
        raise RuntimeError("The foreground window does not belong to the Story host that answered the bridge")
    vk = ord("W")
    if u.GetAsyncKeyState(vk) & 0x8000:
        raise RuntimeError("The movement key is already held")
    scan = u.MapVirtualKeyW(vk, 0)
    u.keybd_event(vk, scan, 0, 0)
    try:
        until = time.monotonic() + .85
        while time.monotonic() < until:
            if u.GetForegroundWindow() != hwnd:
                raise RuntimeError("The game lost focus during its spawn walk")
            time.sleep(.025)
    finally:
        u.keybd_event(vk, scan, 2, 0)


def clear_marker_spawn(site, record):
    def snapshot():
        handoff = call("GET", "/mission/mud3-handoff")
        story = call("GET", "/mission/story")
        offered = call("GET", "/mission/list")["offered"]
        state = call("GET", "/state")
        session, player, screen = state["session"], state["player"], state["screen"]
        if (session["role"] != "host" or session["players"] != 1 or story["running"] or story["failScreen"]
                or not marker_idle(handoff) or handoff["pauseMenu"] or not player["control"] or not player["visible"]
                or player["dead"] or player["down"] or any(screen.get(k) for k in ("cutscene", "fadedOut", "fadingIn", "fadingOut", "loading"))):
            raise RuntimeError("Uncle's spawn preflight requires the idle, playable solo Story host")
        if not any(m["name"].lower() == "mudtown3" and math.dist(m["at"], site) < 1 for m in offered):
            raise RuntimeError("Uncle's original mission marker is no longer offered")
        if math.dist(player["pos"], site) <= 30:
            raise RuntimeError("The host must stay more than 30 metres from Uncle until the guest arrives")
        return handoff

    initial = snapshot()
    def gates(sample):
        return sample["respawnRunning"], bool(sample["stageFlags"] & 4096)
    before = gates(initial)
    record(markerSpawnBefore=dict(respawnRunning=before[0], stageBit=before[1]))
    if before == (False, False):
        return
    if before != (True, True):
        raise RuntimeError("Spawn transition is only partially observed. Check it before starting the marker trial")
    walk_focused_game(initial["processId"])
    until = time.monotonic() + 12
    while time.monotonic() < until:
        sample = snapshot()
        if sample["processId"] != initial["processId"]:
            raise RuntimeError("The Story host process changed during spawn preflight")
        if gates(sample) == (False, False):
            record(markerSpawnAfter=dict(respawnRunning=False, stageBit=False, movementSeconds=.85))
            return
        time.sleep(.25)
    raise RuntimeError("The native spawn transition did not finish after one movement input")


def fail_binding(handoff, state):
    session, stage = state["session"], state["mission"]
    return (handoff["processId"], session["hostId"], session["myId"], session["partyId"],
            handoff["stageRecord"], stage["checkpoint"], stage["checkpointSerial"])


def same_cancel_menu(story, handoff, state, finished, binding, choices):
    return (binding is not None and choices and choices.get("message", 0) > 0
            and story["finished"] == finished and story["running"] in (None, "mudtown3")
            and state["mission"]["running"] in (None, "mudtown3")
            and story["failScreen"] and story.get("failChoices") == choices
            and handoff["record"] == binding[4] and not handoff["pauseMenu"]
            and state["session"]["role"] == "host" and state["session"]["players"] == 1
            and not state["screen"]["loading"] and fail_binding(handoff, state) == binding)


def cancel_button(words):
    def label(first, second):
        for left, right in zip(words, words[1:]):
            if (left["text"].strip().lower(), right["text"].strip().lower()) != (first, second):
                continue
            height = max(left["height"], right["height"])
            gap = right["x"] - left["x"] - left["width"]
            if abs(left["y"] - right["y"]) <= height / 2 and -2 <= gap <= height * 2:
                return (int((left["x"] + right["x"] + right["width"]) / 2), int(left["y"] + left["height"] / 2))
        return None
    return label("cancel", "mission") if label("retry", "checkpoint") else None


def request_cancel_menu(process_id, verify):
    import ctypes
    from ctypes import wintypes
    import winshot

    u = winshot.user32
    hwnd = winshot.find("Red Dead Redemption 2")
    def focused():
        pid = wintypes.DWORD()
        u.GetWindowThreadProcessId.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.DWORD)]
        u.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
        if not process_id or pid.value != process_id or u.GetForegroundWindow() != hwnd:
            raise RuntimeError("MUD3 Cancel Mission requires the bridge's foreground game window")

    focused()
    frame = winshot.capture(hwnd)
    if winshot.last_method != "dxgi":
        raise RuntimeError("MUD3 Cancel Mission requires a fresh DXGI frame")
    with tempfile.TemporaryDirectory() as temp:
        path = Path(temp, "fail-menu.png")
        frame.save(path)
        words = subprocess.check_output(["powershell", "-NoProfile", "-File", str(Path(__file__).with_name("read_game_text.ps1")),
                                         "-ImagePath", str(path)], text=True, timeout=12, creationflags=subprocess.CREATE_NO_WINDOW)
    point = cancel_button(json.loads(words))
    if point is None:
        return False  # the native feed can exist before its labels have faded in
    focused()
    rect = wintypes.RECT()
    u.GetWindowRect(hwnd, ctypes.byref(rect))
    x, y = point
    if ((frame.width, frame.height) != (rect.right - rect.left, rect.bottom - rect.top)
            or not (0 <= x < frame.width and 0 <= y < frame.height)):
        raise RuntimeError("MUD3 fail-menu viewport changed")
    if not verify():
        raise RuntimeError("MUD3 Cancel Mission offer changed during recognition")
    focused()
    backspace = 0x08
    if u.GetAsyncKeyState(backspace) & 0x8000:
        raise RuntimeError("Backspace is already held")
    scan = u.MapVirtualKeyW(backspace, 0)
    u.keybd_event(backspace, scan, 0, 0)
    try:
        until = time.monotonic() + 1.6
        while time.monotonic() < until:
            focused()
            time.sleep(.025)
    finally:
        u.keybd_event(backspace, scan, 2, 0)
    return True


def stop_marker(finished, baseline, record):
    cancelled = failed = False
    binding = choices = None
    idle_since = None
    last = {}
    limit = time.monotonic() + 180
    while time.monotonic() < limit:
        story = call("GET", "/mission/story")
        running = story["running"]
        if running not in (None, "mudtown3"):
            raise RuntimeError(f"marker cleanup unverified: unrelated mission {running} is now running")
        if story["finished"] != finished:
            raise RuntimeError("marker cleanup unverified: finished mission count changed")
        handoff = call("GET", "/mission/mud3-handoff")
        state = call("GET", "/state")
        screen, me = state["screen"], state["player"]
        solo = state["session"]["role"] == "host" and state["session"]["players"] == 1
        owns_stage = running == "mudtown3" and handoff["mainRunning"] and handoff["stageRecord"] == baseline["record"]
        args = {"expectedMission": "mudtown3"}
        if failed and story["failScreen"] and choices is None:
            choices = story.get("failChoices")
        if solo and owns_stage and story["failScreen"] and not cancelled:
            try:
                call("POST", "/mission/cancel", args)
                cancelled = True
            except RuntimeError as exc:
                if not failed or "MUD3 is no longer the active native mission" not in str(exc):
                    raise
        elif failed and not cancelled and story["failScreen"]:
            if not same_cancel_menu(story, handoff, state, finished, binding, choices):
                raise RuntimeError(f"MUD3 cleanup could not verify its fail screen: expected {binding}, offer={choices}, "
                                   f"observed={story.get('failChoices')}, stage={handoff['stageRecord']}")
            def verify():
                return same_cancel_menu(call("GET", "/mission/story"), call("GET", "/mission/mud3-handoff"),
                                        call("GET", "/state"), finished, binding, choices)
            if request_cancel_menu(binding[0], verify):
                cancelled = True
                record(markerCleanup="requested native Cancel Mission", message=choices["message"], stageRecord=binding[4])
        elif (solo and owns_stage and not failed and not cancelled and not story["failScreen"]
              and not (screen["cutscene"] or screen["fadedOut"] or screen["loading"] or me["down"] or me["dead"])):
            selected = call("POST", "/mission/fail", args)
            if selected.get("failing") != "mudtown3":
                raise RuntimeError(f"MUD3 cleanup fail request was not acknowledged: {selected}")
            failed = True
            binding = fail_binding(handoff, state)
        same_flow = (all(handoff.get(k) == baseline.get(k) for k in
                         ("record", "flowState", "stageRecord", "launchHeld", "candidateKind", "candidateRow", "candidateFlags",
                          "introRunning", "introState"))
                     and (handoff["candidateSlot"] >= 0) == (baseline["candidateSlot"] >= 0))
        settled = (solo and running is None and not story["failScreen"] and marker_idle(handoff)
                   and (same_flow or cancelled) and not (screen["cutscene"] or screen["loading"] or screen["fadedOut"]
                                                         or me["down"] or me["dead"]) and me["control"] and me["visible"])
        last = dict(running=running, failScreen=story["failScreen"], solo=solo, handoff=handoff,
                    sameFlow=same_flow, cancelRequested=cancelled, hostControl=me["control"])
        now = time.monotonic()
        if settled:
            if idle_since is None:
                idle_since = now
            if now - idle_since >= 3:
                outcome = ("native cancellation settled" if cancelled else "free roam restored after requested failure"
                           if failed else "pre-consent flow restored")
                record(markerCleanup=outcome, **last)
                return
        else:
            idle_since = None
        time.sleep(1)
    record(markerCleanup="unverified", **last)
    raise RuntimeError(f"marker cleanup unverified after 180 seconds: {json.dumps(last)}")


def trial(seats, trace, entry):
    def record(**values):
        trace.write(json.dumps({"time": round(time.monotonic(), 3), **values}) + "\n")
        trace.flush()

    initial = call("GET", "/state")
    story = call("GET", "/mission/story")
    session = initial["session"]
    if (session["role"] != "host" or session["players"] != 1 or story["running"] or story["failScreen"]
            or initial["screen"]["cutscene"] or initial["player"]["down"] or initial["player"]["dead"]):
        raise RuntimeError("An idle solo Story host is required")
    mission = next((m for m in story["missions"] if m["name"] == "mudtown3"), {})
    if entry == "replay" and not mission.get("replayable"):
        raise RuntimeError("This save has no completed MUD3 replay")
    site = UNCLE
    if entry == "marker":
        offered = call("GET", "/mission/list")["offered"]
        site = next((m["at"] for m in offered if m["name"].lower() == "mudtown3"), None)
        if site is None:
            raise RuntimeError("Uncle is not offering MUD3 in this save")
    if math.dist(initial["player"]["pos"], site) < 30:
        raise RuntimeError("Host is already at the rendezvous")
    host, port, secret = server_args()
    if not ipaddress.ip_address(host).is_loopback:
        raise RuntimeError("Only the local test host is supported")
    if entry == "marker":
        clear_marker_spawn(site, record)
    queued = False
    try:
        with ExitStack() as stack:
            guests = []
            for index, name in enumerate(("Pine", "River", "Trail")[:seats - 1]):
                guest = Bot(stack, str(port), secret, "partner", name, seconds=600)
                guests.append(guest)
                guest.until("mission", {"partyConfirmed": True})
                if entry == "marker":
                    wait(lambda: any(math.dist(point, site) < 2 for point in guest.ask("mission").get("missionMarkers", [])),
                         8, "Guest never received Uncle's offered marker")
                guest.ask("move", owner=session["hostId"], x=site[0]+index, y=site[1], z=site[2])

            def roster():
                ids = {guest.id for guest in guests}
                return [p for p in call("GET", "/net")["roster"] if p["id"] in ids]

            def arrived():
                others = roster()
                return len(others) == len(guests) and all("pos" in p and math.dist(p["pos"], site) < 5 for p in others)

            wait(arrived, 12, "Host did not see all guests at Uncle's camp")
            distance = math.dist(call("GET", "/state")["player"]["pos"], site)
            if distance < 30:
                raise RuntimeError("Host reached the camp before the guests")
            arrival = guests[0].ask("arrive")
            if not arrival["ok"]:
                raise RuntimeError("Guest failed to submit the rendezvous")
            record(seats=seats, firstGuest=guests[0].id, hostDistance=distance, entry=entry)
            last_handoff = {}
            next_handoff = 0
            request_seen = main_seen = False

            def sample_handoff():
                nonlocal last_handoff, next_handoff, request_seen, main_seen
                if entry != "marker" or time.monotonic() < next_handoff:
                    return
                last_handoff = call("GET", "/mission/mud3-handoff")
                next_handoff = time.monotonic() + 1
                request_seen |= bool(last_handoff.get("candidateFlags", 0) & 2048)
                main_seen |= last_handoff["mainRunning"]
                record(handoff=last_handoff, handoffStatus=handoff_status(last_handoff))

            if entry == "marker":
                if not any(math.dist(mark, site) < 2 for mark in arrival.get("missionMarkers", [])):
                    raise RuntimeError("Guest did not receive Uncle's actual start marker")
                sample_handoff()
                baseline = last_handoff
                if not marker_idle(baseline):
                    raise RuntimeError(f"Cannot verify Uncle's idle pre-consent state: {json.dumps(baseline)}")
                def accept():
                    result = bridge.call("POST", "/mission/marker", {"choice": "accept"})
                    if result.get("ok"):
                        return True
                    if result.get("error") != "no guest mission marker offer":
                        raise RuntimeError(result.get("error", "Marker service unavailable"))
                    return False
                wait(accept, 3, "Host never offered to join the guest at Uncle")
            else:
                call("POST", "/mission/replay", {"name": "mudtown3"})
            queued = True
            seen = False
            consent_time = time.monotonic()
            last_opening = {}
            deadline_result = None

            def opening():
                nonlocal seen, main_seen, last_opening, deadline_result
                state = call("GET", "/state")
                screen, current = state["screen"], state["mission"]
                sample_handoff()
                main_seen |= current["running"] == "mudtown3"
                peers = [g.ask("mission") for g in guests]
                first_frame = not seen and screen["cutscene"] and screen["cutsceneName"] == "MUD3_INT"
                if first_frame:
                    seen = True
                    if entry == "marker" and math.dist(state["player"]["pos"], site) > 15:
                        raise RuntimeError("Host did not join the guests within 15 metres of Uncle")
                if entry == "marker" and not seen and time.monotonic() - consent_time > 10:
                    raise RuntimeError("Confirmed marker did not start MUD3_INT within ten seconds")
                last_opening = dict(scene=screen["cutsceneName"], checkpoint=current["checkpoint"], objectives=current["objectives"],
                                    running=current["running"], hostControl=state["player"]["control"], fadedOut=screen["fadedOut"],
                                    visibility=[p.get("puppetVisible") for p in roster()],
                                    peers=[{k:p.get(k) for k in ("scene","run","sequence","sceneStarts","sceneEnds","sceneEnded")} for p in peers])
                record(**last_opening)
                ready = (seen and current["running"] == "mudtown3" and current["checkpoint"] == 0
                         and not screen["cutscene"] and not screen["fadedOut"] and opening_wagon_goal(current)
                         and all(p.get("scene") == "MUD3_INT" and p.get("sceneStarts") == 1
                                 and p.get("sceneEnds") == 1 and p.get("sceneEnded") for p in peers))
                elapsed = time.monotonic() - consent_time
                if deadline_result is None:
                    deadline_result = opening_deadline(elapsed, ready)
                    if deadline_result:
                        record(opening200Seconds=deadline_result, elapsed=round(elapsed, 2), mainSeen=main_seen,
                               sceneSeen=seen, hostControl=last_opening["hostControl"], objectives=current["objectives"])
                if ready:
                    record(openingCompleteSeconds=round(elapsed, 2), opening200Seconds=deadline_result)
                    return state

            try:
                # The prior natural run first reported a main thread 275 seconds after Wake, after the guest left.
                after = wait(opening, 300 if entry == "marker" else 200, "Opening checks did not all pass with the party connected")
            except RuntimeError as exc:
                detail = dict(sceneSeen=seen, mainSeen=main_seen, lastOpening=last_opening,
                              opening200Seconds=deadline_result or opening_deadline(time.monotonic() - consent_time, False) or "interrupted")
                if last_handoff:
                    detail.update(launchRequestSeen=request_seen, handoffStatus=handoff_status(last_handoff), handoff=last_handoff)
                record(openingFailure=str(exc), **detail)
                raise RuntimeError(f"{exc}. Last observations: {json.dumps(detail)}") from exc
            wagon_goals = after["mission"]["objectives"]
            check_host_release(guests, session["hostId"], after["player"]["pos"], roster, record)
            # All party members go down so the game can present its own fail menu.
            for g in guests:
                g.ask("down")
            def party_downed():
                other = roster()
                return len(other) == len(guests) and all(p.get("downed") for p in other)

            wait(party_downed, 10, "Host missed a downed guest")
            old = [g.ask("state", player=session["hostId"]).get("checkpointSerial", 0) for g in guests]
            call("POST", "/mission/fail")
            wait(lambda: call("GET", "/mission/story")["failScreen"], 35, "Rockstar fail menu did not appear")
            call("POST", "/mission/retry-checkpoint")

            def resumed():
                state = call("GET", "/state")
                me, current = state["player"], state["mission"]
                if not (current["running"] == "mudtown3" and current["checkpoint"] == after["mission"]["checkpoint"]
                        and me["control"] and me["visible"] and not me["dead"] and not me["down"] and current["objectives"]):
                    return False
                peers = [g.ask("state", player=session["hostId"]).get("checkpointSerial", 0) for g in guests]
                if len(set(peers)) != 1 or any(not serial or not before or serial == before for serial, before in zip(peers, old)):
                    return False
                if not opening_wagon_goal(current) or not same_goals(wagon_goals, current["objectives"]):
                    return False
                for g in guests:
                    notice = g.ask("mission")
                    if notice.get("sceneStarts") != 1 or not same_goals(wagon_goals, notice.get("objectives") or []):
                        return False
                record(resumed=current, hostControl=me["control"], hostVisible=me["visible"], peerRetrySerials=peers)
                return True

            wait(resumed, 100, "Wagon checkpoint, host control, peer objectives or native retry serial did not return")
            def retry_text():
                current = call("GET", "/state")["mission"]
                if current["running"] != "mudtown3" or current["checkpoint"] != 0:
                    raise RuntimeError("Mission left the opening checkpoint while checking its restored objective text")
                host_text = current.get("objectiveText")
                peer_texts = {g.id: g.ask("mission").get("objectiveText") for g in guests}
                record(retryObjectiveText=dict(host=host_text, peers=peer_texts))
                return bool(host_text) and all(text == host_text for text in peer_texts.values())

            # Marker and retry notices may arrive before the mission republishes its localized prompt.
            wait(retry_text, 15, "Wagon checkpoint resumed, but its localized objective text did not reach every guest")
            if deadline_result == "missed":
                raise RuntimeError("Opening exceeded the 200-second limit. The extended observation verified the late wagon objective and checkpoint retry.")
    finally:
        if queued:
            if entry == "marker":
                stop_marker(story["finished"], baseline, record)
            else:
                stop_replay(story["finished"])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--seats", type=int, choices=(2,3,4), nargs="+", default=[2,3,4])
    parser.add_argument("--entry", choices=("replay", "marker"), default="replay")
    args = parser.parse_args()
    folder = Path(bridge.REPO) / ".ingame" / time.strftime("%Y%m%d-%H%M%S-mud3")
    folder.mkdir(parents=True)
    for seat_count in args.seats:
        with (folder / f"{seat_count}-seats.jsonl").open("w", encoding="utf-8") as f:
            trial(seat_count, f, args.entry)
        print(f"PASS MUD3_INT and checkpoint retry, {seat_count} seats")
