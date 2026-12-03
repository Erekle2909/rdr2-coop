"""Story sweep: replays finished story missions one after another through the game's own "Replay Mission"
launcher, with a live bot guest along, and reports what each mission did.

    python tools/story_sweeper.py                       # 10 missions spread over the story
    python tools/story_sweeper.py --all                 # every finished, replayable mission (overnight)
    python tools/story_sweeper.py --missions mudtown1,winter1 --mission-secs 300
    python tools/story_sweeper.py --list                # what the save has, then stop

Per mission: replay it -> a FakePlayer guest joins and follows -> a simple autopilot (walk to the objective
marker, shoot what attacks us, let the mod's own autopilot drive marked wagons) -> record cutscenes, dialogue,
objectives, checkpoints, what the guest heard, and watchdog alerts. No progress for --stuck-secs (45): screenshot
plus a state dump, then the mission is failed on purpose and the next one starts.

Needs RDR2 in Story Mode, hosting ([Coop] RunServer=Yes), and the mod with the dev bridge. The save folder is
copied before the first replay (the game backs the story up for a replay and restores it after, but a sweep is
long). Artifacts: .ingame/<time>-sweep/ with sweep_report.json and sweep_report.md.
"""
import argparse
import glob
import json
import os
import shutil
import sys
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import rdr2_mcp as b  # noqa: E402

NOTICE_KINDS = ("Cutscene", "Conversation", "Objective", "Companion", "MissionStep", "Mission")


def save_folders():
    home = os.path.expanduser("~")
    out = []
    for docs in [os.path.join(home, "Documents"), *glob.glob(os.path.join(home, "OneDrive*", "Documents"))]:
        p = os.path.join(docs, "Rockstar Games", "Red Dead Redemption 2", "Profiles")
        if os.path.isdir(p):
            out.append(p)
    return out


def backup_saves(out):
    done = []
    for i, src in enumerate(save_folders()):
        dst = os.path.join(out, f"save-backup-{i}")
        shutil.copytree(src, dst)
        done.append(dst)
    return done


def pick(story, a):
    ok = [m for m in story if m.get("done") and m.get("replayable")]
    if a.missions:
        want = [w.strip().lower() for w in a.missions.split(",") if w.strip()]
        return [m for m in story if m["name"].lower() in want]
    if a.all or len(ok) <= a.count:
        return ok
    step = (len(ok) - 1) / (a.count - 1)
    return [ok[round(i * step)] for i in range(a.count)]


class Pilot:
    """Walks to the nearest objective marker and shoots whatever is fighting us; the mod drives marked wagons."""

    def __init__(self):
        self.last_move = None
        self.firing_until = 0

    def step(self, st):
        p = st.get("player") or {}
        if p.get("dead") or (st.get("screen") or {}).get("cutscene") or (st.get("mission") or {}).get("dialogue"):
            return "wait"
        near = b.call("GET", "/nearby", {"radius": 60, "limit": 60}).get("entities", [])
        fighters = [e for e in near if e.get("combat") and not e.get("dead") and e.get("kind") in ("ped", "mirror")]
        if fighters and time.time() >= self.firing_until:
            t = min(fighters, key=lambda e: e.get("dist", 999))
            b.call("POST", "/act/combat", {"action": "shoot", "target": t["handle"], "ms": 4000})
            self.firing_until = time.time() + 4
            return f"shoot {t['handle']}"
        goals = (st.get("mission") or {}).get("objectives") or []
        if not goals or p.get("vehicle"):
            return "idle" if not goals else "driving (mod autopilot)"
        me = p.get("pos") or [0, 0, 0]
        g = min(goals, key=lambda v: (v[0] - me[0]) ** 2 + (v[1] - me[1]) ** 2)
        if ((g[0] - me[0]) ** 2 + (g[1] - me[1]) ** 2) ** 0.5 < 4:
            return "at marker"
        if self.last_move != tuple(round(x) for x in g):
            self.last_move = tuple(round(x) for x in g)
            b.call("POST", "/act/move", {"x": g[0], "y": g[1], "z": g[2], "speed": 3})
        return f"to {g[0]:.0f},{g[1]:.0f}"


def signature(st):
    m = st.get("mission") or {}
    p = (st.get("player") or {}).get("pos") or [0, 0, 0]
    return (m.get("checkpoint"), json.dumps(m.get("objectives")), m.get("dialogue"), m.get("dialogueLine"),
            (st.get("screen") or {}).get("cutsceneName"), round(p[0] / 5), round(p[1] / 5))


def sweep_one(m, a, out, bot_cls):
    name = m["name"]
    d = os.path.join(out, name)
    os.makedirs(d, exist_ok=True)
    rec = {"name": name, "record": m["record"], "result": None, "secs": 0, "cutscenes": [], "dialogues": [],
           "checkpoints": [], "objectivesSeen": 0, "guest": {}, "watchdog": [], "notes": []}

    def dump(tag):
        for path, params in (("/state", None), ("/nearby", {"radius": 80}), ("/net", None), ("/log", {"max": 200})):
            with open(os.path.join(d, f"{tag}-{path.strip('/')}.json"), "w", encoding="utf-8") as f:
                json.dump(b.call("GET", path, params), f, indent=1)
        try:
            rec.setdefault("shots", []).append(b.shot(os.path.join(d, tag + ".png")))
        except BaseException as e:  # noqa: BLE001
            rec["notes"].append(f"screenshot {tag} failed: {e}")

    b.call("POST", "/watchdog", {"reset": "1"})
    r = b.call("POST", "/mission/replay", {"name": name})
    if not r.get("ok"):
        rec["result"] = "launch refused"
        rec["notes"].append(json.dumps(r))
        return rec
    t0 = time.time()
    while time.time() - t0 < 90:   # the launcher fades out, moves us and starts the mission script
        time.sleep(2)
        story = b.call("GET", "/mission/story")
        rp = story.get("replay") or {}
        if story.get("running"):
            break
        if rp.get("state") == "failed":
            rec["result"] = "launch failed"
            rec["notes"].append(rp.get("error"))
            dump("launch-failed")
            return rec
    else:
        rec["result"] = "launch timed out"
        dump("launch-timeout")
        return rec
    rec["launchSecs"] = round(time.time() - t0)
    rec["notes"].append(f"stack {(b.call('GET', '/mission/story').get('replay') or {}).get('stack')}")
    dump("00-start")

    bot = None
    if not a.no_bot:
        bot = bot_cls("Guest1", log_dir=d)
        if bot.wait_for("joined", 20):
            bot.send({"cmd": "follow", "dist": 5})
        else:
            rec["notes"].append("guest bot did not join")
    b.call("POST", "/world/env", {"autopilot": "1", "godmode": "1" if a.godmode else "0"})

    pilot = Pilot()
    start = time.time()
    last_sig, last_change = None, time.time()
    shots = 0
    try:
        while True:
            time.sleep(2)
            st = b.call("GET", "/state")
            if not st.get("ok", True) and "error" in st:
                rec["notes"].append("bridge: " + st["error"])
                time.sleep(3)
                continue
            m_ = st.get("mission") or {}
            if not m_.get("running"):
                rec["result"] = "finished"
                break
            sc = (st.get("screen") or {}).get("cutsceneName")
            if sc and sc not in rec["cutscenes"]:
                rec["cutscenes"].append(sc)
            if m_.get("dialogue") and m_["dialogue"] not in rec["dialogues"]:
                rec["dialogues"].append(m_["dialogue"])
            if m_.get("checkpoint") not in rec["checkpoints"]:
                rec["checkpoints"].append(m_.get("checkpoint"))
            if m_.get("objectives"):
                rec["objectivesSeen"] += 1
            action = pilot.step(st)
            sig = signature(st)
            if sig != last_sig:
                last_sig, last_change = sig, time.time()
            elif (st.get("screen") or {}).get("cutscene") or m_.get("dialogue"):
                last_change = time.time()   # a long cutscene or conversation is progress
            if time.time() - start >= shots * 30:
                shots += 1
                try:
                    b.shot(os.path.join(d, f"t{int(time.time() - start):04d}.png"))
                except BaseException:  # noqa: BLE001
                    pass
            if time.time() - last_change > a.stuck_secs:
                rec["result"] = "stuck"
                rec["notes"].append(f"no progress for {a.stuck_secs:.0f} s (last action: {action})")
                dump("stuck")
                skip(rec, d)
                break
            if time.time() - start > a.mission_secs:
                rec["result"] = "time limit"
                dump("time-limit")
                skip(rec, d)
                break
    finally:
        rec["secs"] = round(time.time() - start)
        wd = b.call("GET", "/watchdog")
        rec["watchdog"] = wd.get("violations", [])
        if bot:
            notices = {}
            for e in bot.events:
                if e.get("ev") == "notice":
                    notices[e.get("kind")] = notices.get(e.get("kind"), 0) + 1
            rec["guest"] = {"joined": bot.count("joined") > 0, "notices": notices,
                            "errors": [e.get("error") for e in bot.events if e.get("ev") == "error"][:5]}
            bot.quit()
        b.call("POST", "/act/combat", {"action": "stop"})
        b.call("POST", "/world/env", {"autopilot": "0", "clearWanted": "1"})
        settle(rec)
    return rec


def skip(rec, d):
    """Fail the mission on purpose, then get past the game's fail screen (which key does it is logged)."""
    b.call("POST", "/mission/fail")
    time.sleep(8)
    try:
        b.shot(os.path.join(d, "fail-screen.png"))
    except BaseException:  # noqa: BLE001
        pass
    import ingame
    # The death screen needs Enter HELD to pick its option (Retry Checkpoint); a tap does nothing.
    for key, hold in (("enter", 2.5), ("enter", 4.0), ("escape", 0.1)):
        try:
            ingame.press(key, hold=hold)
        except BaseException as e:  # noqa: BLE001
            rec["notes"].append(f"key {key}: {e}")
        t = time.time()
        while time.time() - t < 20:
            st = b.call("GET", "/state")
            if not (st.get("mission") or {}).get("running"):
                rec["notes"].append(f"left the mission after failing it ({key} held {hold} s)")
                return
            if not (st.get("player") or {}).get("dead"):
                rec["notes"].append(f"death screen passed with {key} held {hold} s: back at a checkpoint, mission still running")
                rec["retried"] = True
                return
            time.sleep(2)
    rec["notes"].append("could not leave the mission after failing it")


def settle(rec, secs=90):
    """Wait for the story to come back after the replay: no mission, screen up, launcher gone."""
    t = time.time()
    while time.time() - t < secs:
        st = b.call("GET", "/state")
        story = b.call("GET", "/mission/story")
        scr = st.get("screen") or {}
        if not (st.get("mission") or {}).get("running") and not scr.get("fadedOut") and not scr.get("loading") \
                and not (story.get("replay") or {}).get("launcherRunning"):
            return
        time.sleep(3)
    rec["notes"].append("game not back to free roam 90 s after the mission")


def write_reports(out, run):
    with open(os.path.join(out, "sweep_report.json"), "w", encoding="utf-8") as f:
        json.dump(run, f, indent=1)
    lines = [f"# Story sweep {run['started']}", "",
             f"{sum(r['result'] == 'finished' for r in run['missions'])} finished, "
             f"{sum(r['result'] in ('stuck', 'time limit') for r in run['missions'])} skipped, "
             f"{sum((r['result'] or '').startswith('launch') for r in run['missions'])} did not start, "
             f"of {len(run['missions'])}.", "",
             "| Mission | Result | Time | Cutscenes | Dialogue | Checkpoints | Guest heard | Watchdog | Notes |",
             "|---|---|---|---|---|---|---|---|---|"]
    for r in run["missions"]:
        heard = ", ".join(f"{k} {v}" for k, v in sorted((r.get("guest") or {}).get("notices", {}).items())) or "-"
        lines.append(f"| {r['name']} | {r['result']} | {r['secs']} s | {len(r['cutscenes'])} | {len(r['dialogues'])} | "
                     f"{len([c for c in r['checkpoints'] if c is not None])} | {heard} | {len(r['watchdog'])} | "
                     f"{'; '.join(str(n) for n in r['notes'])} |")
    with open(os.path.join(out, "sweep_report.md"), "w", encoding="utf-8") as f:
        f.write("\n".join(lines) + "\n")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--all", action="store_true")
    ap.add_argument("--count", type=int, default=10)
    ap.add_argument("--missions", default="")
    ap.add_argument("--list", action="store_true")
    ap.add_argument("--mission-secs", type=float, default=600)
    ap.add_argument("--stuck-secs", type=float, default=45)
    ap.add_argument("--no-bot", action="store_true")
    ap.add_argument("--godmode", action="store_true", help="keep our player from dying (off: deaths are a result too)")
    ap.add_argument("--no-deploy", action="store_true")
    ap.add_argument("--keep-on", action="store_true")
    a = ap.parse_args()

    out = os.path.join(b.REPO, ".ingame", time.strftime("%Y%m%d-%H%M%S") + "-sweep")
    os.makedirs(out, exist_ok=True)
    if a.no_deploy:
        b.bridge_on()
        ready = b.wait_ready(30)
    else:
        ready = b.deploy()
    if not ready.get("ok"):
        print("bridge not answering:", ready)
        return 1
    story = b.call("GET", "/mission/story")
    if not story.get("ok"):
        print("no mission list:", story)
        return 1
    missions = story["missions"]
    if a.list:
        for m in missions:
            print(f"{m['record']:4d} {m['name']:<16} state {m['state']} {'done' if m['done'] else '':4} "
                  f"{'replayable' if m['replayable'] else ''} {'offered' if m['offered'] else ''}")
        return 0
    chosen = pick(missions, a)
    print(f"sweeping {len(chosen)}: {', '.join(m['name'] for m in chosen)}", flush=True)
    run = {"started": time.strftime("%Y-%m-%d %H:%M"), "saveBackups": backup_saves(out), "missions": []}
    bot_cls = None
    if not a.no_bot:
        import ingame
        ingame.build_bot()
        from bots_live import Bot
        bot_cls = Bot
    try:
        for m in chosen:
            print(f"== {m['name']} (record {m['record']})", flush=True)
            r = sweep_one(m, a, out, bot_cls)
            run["missions"].append(r)
            print(f"   {r['result']} in {r['secs']} s; cutscenes {len(r['cutscenes'])}, dialogue {len(r['dialogues'])}, "
                  f"watchdog {len(r['watchdog'])}; {'; '.join(str(n) for n in r['notes'])}", flush=True)
            write_reports(out, run)
            if (r["result"] or "").startswith("launch") and len(run["missions"]) == 1 and a.missions == "":
                print("the first replay didn't start: stopping (see its notes)")
                break
    finally:
        b.call("POST", "/world/env", {"autopilot": "0", "godmode": "0", "clearWanted": "1"})
        if not a.keep_on:
            b.bridge_off()
        write_reports(out, run)
    print(f"report: {os.path.join(out, 'sweep_report.md')}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
