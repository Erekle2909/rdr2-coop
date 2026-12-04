"""Guided playtest: a person plays story missions as host, a live bot guest rides along, and everything the host's
game sees is recorded per mission, so a co-op bug comes with its own evidence. Nobody has to send logs.

    python tools/playtest.py                      # deploy, then the next missions of the plan, one by one
    python tools/playtest.py --round 1            # just round 1 (mudtown2, hunting1)
    python tools/playtest.py --missions mudtown2  # these missions, in this order
    python tools/playtest.py --free               # launch nothing: record whatever is played (real story too)
    python tools/playtest.py --plan               # the plan and what is done so far

At the keyboard (the game keeps focus; the tool only reads):
    F8 tap        mark "something is wrong here": state, partners, nearby people, mod log and a screenshot are saved
    F8 tap        between missions: start the next one (the mod's feed line says which)
    F8 hold 2 s   end the session after this mission (or now, between missions)

Per mission (.ingame/<time>-playtest/<n>-<mission>/): timeline.jsonl (one line per change: cutscenes, fades,
dialogue, checkpoints, objectives, deaths, the guest's stand-in), samples.jsonl (every second: player, partners,
screen), nearby.jsonl (people around, every 10 s), modlog.txt, bot.jsonl (what the guest heard), marks/, shots/,
report.md. The session's summary: playtest_report.md and playtest_report.json. Progress: .ingame/playtest-progress.json.

Needs the game in Story Mode hosting ([Coop] RunServer=Yes) and pauseOnFocusLoss off. The save folder is copied
before the first replay. The settings file is read for port and password (for the bot) and never printed or copied.
"""
import argparse
import ctypes
import glob
import json
import os
import subprocess
import sys
import threading
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import rdr2_mcp as b  # noqa: E402

# Missions players actually reach first. Script names (the mod's MissionProbe list); winter1 is left out of the
# rounds because its replay stays on a black screen (story sweep round 7); ask for it by name to try it anyway.
ROUNDS = {
    1: ["mudtown2", "hunting1"],                                  # the Discord/video bugs: brawl, vanished guest, camp return
    2: ["winter2", "winter4"],                                    # chapter 1
    3: ["mudtown1", "mudtown3", "mudtown3b", "mudtown4", "mudtown5", "mary1", "saloon1", "utopia1", "utopia2",
        "sean1", "bounty1", "reverend1", "feud1", "cornwall1"],   # chapter 2
}
PROGRESS = os.path.join(b.REPO, ".ingame", "playtest-progress.json")
VK = {"f8": 0x77, "f6": 0x75, "f12": 0x7B}
LOGS = ("RDR2Coop.log", "RDR2Coop.Core.log", "RDR2Coop.Host.log", "RDR2Coop.missions.log")


def now():
    return time.strftime("%H:%M:%S")


def say(text):
    """One line in the mod's feed, so the player knows what the tool is doing without looking away."""
    b.call("POST", "/world/say", {"text": "Playtest: " + text})
    print(f"{now()} {text}", flush=True)


# ---- the key ---------------------------------------------------------------------------------------------------

class Key:
    """Polls one key system-wide (GetAsyncKeyState) without taking focus: taps and 2 s holds."""

    def __init__(self, name):
        self.vk = VK[name.lower()]
        self.taps = 0
        self.held = False
        self._lock = threading.Lock()
        threading.Thread(target=self._run, daemon=True).start()

    def _run(self):
        user32 = ctypes.WinDLL("user32")
        down_at = None
        while True:
            down = bool(user32.GetAsyncKeyState(self.vk) & 0x8000)
            t = time.time()
            if down and down_at is None:
                down_at = t
            elif down and down_at and t - down_at >= 2 and not self.held:
                with self._lock:
                    self.held = True
                say("F8 held: the session ends after this mission")
            elif not down and down_at is not None:
                if t - down_at < 2:
                    with self._lock:
                        self.taps += 1
                down_at = None
            time.sleep(0.03)

    def take_tap(self):
        with self._lock:
            if self.taps:
                self.taps -= 1
                return True
            return False


# ---- capture ---------------------------------------------------------------------------------------------------

class Jsonl:
    def __init__(self, path):
        self.f = open(path, "a", encoding="utf-8")

    def put(self, obj):
        self.f.write(json.dumps(obj, separators=(",", ":")) + "\n")
        self.f.flush()

    def close(self):
        self.f.close()


def shot(path, notes):
    """A screenshot hands focus to a helper window for ~0.3 s (a focused game can't be read), so it is only taken
    when it matters: marks, scene changes, problems."""
    try:
        r = b.shot(path)
        if r.get("stale"):
            notes.append(f"screenshot {os.path.basename(path)} may be an old frame")
        return os.path.basename(path)
    except BaseException as e:  # noqa: BLE001
        notes.append(f"screenshot {os.path.basename(path)} failed: {e}")
        return None


def tail_file(src, dst, max_bytes=4 * 1024 * 1024):
    if not os.path.exists(src):
        return False
    with open(src, "rb") as f:
        f.seek(0, 2)
        size = f.tell()
        f.seek(max(0, size - max_bytes))
        data = f.read()
    with open(dst, "wb") as f:
        f.write(data)
    return True


def game_running():
    try:
        out = subprocess.run(["tasklist", "/FI", "IMAGENAME eq RDR2.exe", "/NH"], capture_output=True, text=True, timeout=10).stdout
        return "RDR2.exe" in out
    except Exception:  # noqa: BLE001
        return None


def crash_dumps(since):
    found = []
    for d in (os.path.join(os.environ.get("LOCALAPPDATA", ""), "CrashDumps"), b.GAME):
        for p in glob.glob(os.path.join(d, "*.dmp")):
            if os.path.getmtime(p) >= since:
                found.append(p)
    return found


class ModLog:
    """The bridge's log lines since the last call (numbered), appended to modlog.txt."""

    def __init__(self, path):
        self.path = path
        self.after = 0
        self.lines = 0

    def pull(self):
        r = b.call("GET", "/log", {"after": self.after, "max": 400}, timeout=5)
        new = r.get("lines") or []
        if not new:
            return []
        with open(self.path, "a", encoding="utf-8") as f:
            for line in new:
                f.write(line + "\n")
                seq = line.split(" ", 1)[0]
                if seq.isdigit():
                    self.after = max(self.after, int(seq))
        self.lines += len(new)
        return new


# ---- one mission (or one free stretch) ----------------------------------------------------------------------------

STANDIN_GRACE_S = 6     # a stand-in may be hidden or missing this long after a scene before it counts as a problem
HITCH_MS = 1500         # a frame gap this long is a freeze worth a line


class Recorder:
    def __init__(self, d, bot, key, label):
        self.d = d
        self.bot = bot
        self.key = key
        self.label = label
        os.makedirs(os.path.join(d, "shots"), exist_ok=True)
        os.makedirs(os.path.join(d, "marks"), exist_ok=True)
        self.timeline = Jsonl(os.path.join(d, "timeline.jsonl"))
        self.samples = Jsonl(os.path.join(d, "samples.jsonl"))
        self.nearby = Jsonl(os.path.join(d, "nearby.jsonl"))
        self.modlog = ModLog(os.path.join(d, "modlog.txt"))
        self.t0 = time.time()
        self.prev = {}
        self.events = []
        self.problems = []
        self.marks = []
        self.notes = []
        self.cutscenes, self.dialogues, self.checkpoints = [], [], []
        self.fail_screens = 0
        self.on_fail_screen = False
        self.auto_shots = True
        self.scene_until = 0          # stand-in checks wait while a scene (and a little after) runs
        self.standin_bad_since = {}   # partner id -> (since, why)
        self.standin_said = set()
        self.last_nearby = 0
        self.mark_n = 0
        self.guest_shots = 0
        self.guest_kills = 0
        self.guest_targets = set()
        self.guest_seen = set()

    def t(self):
        return round(time.time() - self.t0, 1)

    def event(self, what, **kw):
        e = {"t": self.t(), "at": now(), "ev": what, **kw}
        self.timeline.put(e)
        self.events.append(e)
        return e

    def problem(self, kind, detail, take_shot=True):
        e = self.event("PROBLEM", kind=kind, detail=detail)
        if take_shot and self.auto_shots:
            e["shot"] = shot(os.path.join(self.d, "shots", f"problem-{len(self.problems) + 1:02d}-{kind}.png"), self.notes)
        self.problems.append(e)
        print(f"{now()}   problem: {kind}: {detail}", flush=True)

    def dump(self, folder, tag):
        os.makedirs(folder, exist_ok=True)
        for path, params in (("/state", None), ("/net", None), ("/nearby", {"radius": 100, "limit": 200}), ("/watchdog", None)):
            with open(os.path.join(folder, f"{tag}-{path.strip('/')}.json"), "w", encoding="utf-8") as f:
                json.dump(b.call("GET", path, params), f, indent=1)
        log = b.log_tail(300)
        with open(os.path.join(folder, f"{tag}-modlog-tail.txt"), "w", encoding="utf-8") as f:
            f.write("\n".join(log.get("lines") or [log.get("error", "")]) + "\n")

    def mark(self):
        self.mark_n += 1
        tag = f"mark-{self.mark_n:02d}"
        folder = os.path.join(self.d, "marks")
        self.dump(folder, tag)
        s = shot(os.path.join(folder, tag + ".png"), self.notes)
        e = self.event("MARK", n=self.mark_n, shot=s)
        self.marks.append(e)
        say(f"mark {self.mark_n} saved")

    # -- one tick -------------------------------------------------------------------------------------------------

    def tick(self):
        st = b.call("GET", "/state", timeout=5)
        if not st.get("ok"):
            return st
        net = b.call("GET", "/net", timeout=5)
        p = st.get("player") or {}
        m = st.get("mission") or {}
        scr = st.get("screen") or {}
        partners = [r for r in net.get("roster", []) if r.get("id") != net.get("myId")]
        self.samples.put({"t": self.t(), "pos": p.get("pos"), "hp": p.get("health"), "dead": p.get("dead"), "down": p.get("down"),
                          "mount": bool(p.get("mount")), "veh": bool(p.get("vehicle")), "mission": m.get("running"),
                          "cp": m.get("checkpoint"), "dlg": m.get("dialogue"), "goals": len(m.get("objectives") or []),
                          "scene": scr.get("cutscene"), "cut": scr.get("cutsceneName"), "faded": scr.get("fadedOut"),
                          "loading": scr.get("loading"), "gapMs": st.get("lastFrameGapMs"), "hw": (st.get("hostWorld") or {}).get("state"),
                          "mirrors": (st.get("worlds") or {}).get("mirrors"), "partners": [
                              {k: r.get(k) for k in ("id", "name", "heardAgeMs", "puppet", "puppetDrift", "puppetVisible", "puppetAlpha",
                                                     "puppetDist", "cutsceneHidden", "downed")} for r in partners]})

        cur = {"mission": m.get("running"), "cutscene": scr.get("cutsceneName") or (scr.get("cutscene") or None),
               "dialogue": m.get("dialogue"), "checkpoint": m.get("checkpoint"), "goals": len(m.get("objectives") or []),
               "faded": bool(scr.get("fadedOut")), "loading": bool(scr.get("loading")), "dead": bool(p.get("dead")),
               "down": bool(p.get("down")), "mount": bool(p.get("mount")), "vehicle": bool(p.get("vehicle")),
               "hostWorld": (st.get("hostWorld") or {}).get("state"), "players": (st.get("session") or {}).get("players")}
        pv = self.prev
        scene_now = bool(scr.get("cutscene") or scr.get("fadedOut") or scr.get("loading") or scr.get("fadingOut") or scr.get("fadingIn"))
        if scene_now:
            self.scene_until = time.time() + STANDIN_GRACE_S
        for k, v in cur.items():
            if pv.get(k, "<none>") == v:
                continue
            old = pv.get(k)
            if k == "cutscene":
                if not v and not old:
                    continue
                if v and v is not True and v not in self.cutscenes:
                    self.cutscenes.append(v)
                self.event("cutscene start" if v else "cutscene end", name=v if v else old)
                if v:
                    self._later_shot(2.5, f"cutscene-{len(self.cutscenes):02d}-start")
                elif pv:
                    self._later_shot(STANDIN_GRACE_S + 1, f"cutscene-{len(self.cutscenes):02d}-after")
            elif k == "dialogue":
                if v and v not in self.dialogues:
                    self.dialogues.append(v)
                if v:
                    self.event("dialogue", root=v)
            elif k == "checkpoint":
                if v not in self.checkpoints:
                    self.checkpoints.append(v)
                if pv:
                    self.event("checkpoint", value=v, was=old)
            elif pv or v:
                self.event(k, value=v, was=old)
        self.prev = cur

        if (st.get("lastFrameGapMs") or 0) >= HITCH_MS:
            self.event("freeze", gapMs=st.get("lastFrameGapMs"))

        # The guest's stand-in, as the host's eye gets it.
        if not partners and self.bot is not None:
            self._standin(0, "no partner in the roster (the guest dropped?)")
        for r in partners:
            pid = r.get("id")
            why = None
            if not r.get("puppet"):
                why = "no stand-in"
            elif r.get("puppetVisible") is False or (r.get("puppetAlpha") is not None and r.get("puppetAlpha") < 255):
                why = f"stand-in exists but unseen (visible {r.get('puppetVisible')}, alpha {r.get('puppetAlpha')})"
            elif (r.get("puppetDrift") or 0) > 25:
                why = f"stand-in {r.get('puppetDrift')} m from where the guest is"
            elif (r.get("heardAgeMs") or 0) > 5000:
                why = f"nothing heard from the guest for {r.get('heardAgeMs') / 1000:.0f} s"
            self._standin(pid, why if not scene_now and time.time() >= self.scene_until else None, r.get("name"))

        if time.time() - self.last_nearby >= 10:
            self.last_nearby = time.time()
            near = b.call("GET", "/nearby", {"radius": 60, "limit": 80}, timeout=5).get("entities", [])
            peds = [e for e in near if e.get("kind") in ("ped", "mirror")]
            self.nearby.put({"t": self.t(), "n": len(near), "peds": len(peds),
                             "combat": sum(1 for e in peds if e.get("combat")), "ragdoll": sum(1 for e in peds if e.get("ragdoll")),
                             "dead": sum(1 for e in peds if e.get("dead")), "entities": near})
        self.modlog.pull()
        if self.bot is not None:
            for e in self.bot.drain():
                if e.get("ev") in ("disconnected", "error") and "no NPC to shoot" not in (e.get("error") or ""):
                    self.event("guest " + e["ev"], detail=e.get("error") or e.get("reason"))
                elif e.get("ev") == "shot" and e.get("assist"):
                    self.guest_shots += 1
                    self.guest_targets.add(e.get("entity"))
                    if e.get("entity") not in self.guest_seen:
                        self.guest_seen.add(e.get("entity"))
                        self.event("guest fights", entity=e.get("entity"), model=e.get("model"), hp=e.get("npcHealthPct"), dist=round(e.get("dist") or 0, 1))
                elif e.get("ev") == "killed":
                    self.guest_kills += 1
                    self.event("guest's target died", entity=e.get("entity"), model=e.get("model"))
        return st

    def _standin(self, pid, why, name=None):
        if why is None:
            if pid in self.standin_bad_since:
                since, was = self.standin_bad_since.pop(pid)
                if pid in self.standin_said:
                    self.event("stand-in back", partner=name, after_s=round(time.time() - since, 1))
                    self.standin_said.discard(pid)
            return
        if pid not in self.standin_bad_since:
            self.standin_bad_since[pid] = (time.time(), why)
            return
        since, _ = self.standin_bad_since[pid]
        if time.time() - since >= STANDIN_GRACE_S and pid not in self.standin_said:
            self.standin_said.add(pid)
            self.problem("guest", f"{name or 'guest'}: {why} for {time.time() - since:.0f} s outside any scene")

    def _later_shot(self, secs, tag):
        if not self.auto_shots:
            return

        def go():
            time.sleep(secs)
            shot(os.path.join(self.d, "shots", tag + ".png"), self.notes)
        threading.Thread(target=go, daemon=True).start()

    def close(self):
        for j in (self.timeline, self.samples, self.nearby):
            j.close()


# ---- the bot -------------------------------------------------------------------------------------------------------

class Guest:
    """One FakePlayer --live guest that follows the player, rejoins when it drops, and keeps what it hears."""

    def __init__(self, log_dir, fight=True):
        from bots_live import Bot
        self._cls = Bot
        self.log_dir = log_dir
        self.fight = fight
        self.bot = None
        self.seen = 0
        self.start()

    def start(self):
        self.bot = self._cls("Guest1", log_dir=self.log_dir)
        self.seen = 0
        if self.bot.wait_for("joined", 25):
            self.bot.send({"cmd": "follow", "dist": 4})
            if self.fight:   # shoots the nearest hostile of the host's world on its own, as a partner would
                self.bot.send({"cmd": "assist", "on": True})
            return True
        return False

    def drain(self):
        ev = self.bot.events[self.seen:]
        self.seen += len(ev)
        return ev

    def notices(self, since=0):
        out = {}
        for e in self.bot.events[since:]:
            if e.get("ev") == "notice":
                out[e.get("kind")] = out.get(e.get("kind"), 0) + 1
        return out

    def alive(self):
        return self.bot.p.poll() is None

    def quit(self):
        self.bot.quit()


# ---- the run ---------------------------------------------------------------------------------------------------------

def load_progress():
    try:
        with open(PROGRESS, encoding="utf-8") as f:
            return json.load(f)
    except (OSError, ValueError):
        return {"done": {}}


def save_progress(pr):
    os.makedirs(os.path.dirname(PROGRESS), exist_ok=True)
    with open(PROGRESS, "w", encoding="utf-8") as f:
        json.dump(pr, f, indent=1)


def plan(a, pr):
    if a.missions:
        return [x.strip().lower() for x in a.missions.split(",") if x.strip()]
    rounds = [a.round] if a.round else sorted(ROUNDS)
    todo = [m for r in rounds for m in ROUNDS[r] if a.again or m not in pr["done"]]
    return todo


def wait_tap_or_hold(key, secs=None):
    """True on a tap, False on a hold (or the time running out)."""
    end = time.time() + secs if secs else None
    key.taps = 0   # a tap left over from the mission is not a start
    while end is None or time.time() < end:
        if key.held:
            return False
        if key.take_tap():
            return True
        time.sleep(0.1)
    return False


def run_mission(name, a, out, n, key, guest, story_before):
    import story_sweeper as sw
    d = os.path.join(out, f"{n:02d}-{name}")
    rec = Recorder(d, guest, key, name)
    rec.auto_shots = not a.marks_only
    result = {"name": name, "dir": d, "result": None}
    b.call("POST", "/watchdog", {"reset": "1"})
    if name != "(free)":
        r = b.call("POST", "/mission/replay", {"name": name})
        if not r.get("ok"):
            result["result"] = "launch refused: " + (r.get("error") or json.dumps(r))
            say(f"{name} would not start ({result['result']})")
            rec.close()
            return result
        rec.event("replay asked")
        say(f"{name} is starting - play it as you would")
    started = time.time()
    seen_running = False
    lost_since = None
    try:
        while True:
            time.sleep(1)
            if key.take_tap():
                rec.mark()
            st = rec.tick()
            if not st.get("ok"):
                lost_since = lost_since or time.time()
                if time.time() - lost_since > 20:
                    running = game_running()
                    rec.event("bridge lost", gameRunning=running)
                    result["result"] = "GAME CLOSED (crash?)" if running is False else "bridge lost (mod script stopped?)"
                    rec.problems.append({"t": rec.t(), "kind": "crash" if running is False else "bridge", "detail": result["result"]})
                    break
                continue
            lost_since = None
            if guest is not None and not guest.alive():
                rec.event("guest bot exited; restarting it")
                guest.start()
            m = st.get("mission") or {}
            story = None
            if m.get("running"):
                seen_running = True
            if name == "(free)":
                if key.held:
                    result["result"] = "ended by the player"
                    break
                continue
            if not seen_running and time.time() - started > 120:
                result["result"] = "did not start in 2 min"
                rec.problem("launch", "the replay did not start within 2 minutes")
                break
            if seen_running and not m.get("running"):
                story = b.call("GET", "/mission/story")
                if story.get("failScreen"):
                    continue
                result["result"] = "ended"
                break
            if seen_running and int(time.time()) % 5 == 0:
                story = b.call("GET", "/mission/story")
                if story.get("failScreen") and not rec.on_fail_screen:
                    rec.fail_screens += 1
                    rec.event("fail screen")
                rec.on_fail_screen = bool(story.get("failScreen"))
    finally:
        result["secs"] = round(time.time() - started)
        wd = b.call("GET", "/watchdog", timeout=5)
        result["watchdog"] = wd.get("violations", [])
        with open(os.path.join(d, "watchdog.json"), "w", encoding="utf-8") as f:
            json.dump(wd, f, indent=1)
        if result["result"] and result["result"].startswith(("GAME", "bridge")):
            for fn in LOGS:
                tail_file(os.path.join(b.SCRIPTS, fn), os.path.join(d, fn))
            result["dumps"] = crash_dumps(started)
        else:
            rec.modlog.pull()
            tail_file(os.path.join(b.SCRIPTS, "RDR2Coop.missions.log"), os.path.join(d, "RDR2Coop.missions.log"), 1024 * 1024)
        if guest is not None:
            result["guestHeard"] = guest.notices()
        result.update(cutscenes=rec.cutscenes, dialogues=rec.dialogues, checkpoints=[c for c in rec.checkpoints if c is not None],
                      failScreens=rec.fail_screens, problems=rec.problems, marks=rec.marks, notes=rec.notes,
                      freezes=sum(1 for e in rec.events if e["ev"] == "freeze"), modLogLines=rec.modlog.lines,
                      guestFight={"shots": rec.guest_shots, "targets": len(rec.guest_targets), "died": rec.guest_kills})
        rec.close()
        write_mission_report(result, rec.events)
    if name != "(free)" and result["result"] == "ended" and story_before is not None:
        try:
            result["storyBack"] = sw.settle(result, story_before, 180)
        except sw.BridgeLost as e:
            result["storyBack"] = False
            result["notes"].append(str(e))
    return result


def write_mission_report(r, events):
    lines = [f"# {r['name']}: {r['result']} ({r.get('secs', 0)} s)", ""]
    lines += [f"- Cutscenes: {len(r['cutscenes'])} ({', '.join(r['cutscenes']) or '-'})",
              f"- Dialogue roots: {len(r['dialogues'])}; checkpoints: {len(r['checkpoints'])}; fail screens: {r['failScreens']}",
              f"- Freezes over {HITCH_MS} ms: {r['freezes']}; watchdog alerts: {len(r['watchdog'])}",
              f"- Guest heard: {', '.join(f'{k} {v}' for k, v in sorted((r.get('guestHeard') or {}).items())) or '-'}",
              f"- Guest fought: {r['guestFight']['shots']} shots at {r['guestFight']['targets']} hostiles, {r['guestFight']['died']} of them died",
              f"- Marks (F8): {len(r['marks'])}; problems found: {len(r['problems'])}", ""]
    if r["problems"]:
        lines += ["## Problems", ""] + [f"- {p['t']} s: **{p['kind']}** {p['detail']}" for p in r["problems"]] + [""]
    if r["watchdog"]:
        lines += ["## Watchdog", ""] + [f"- {v.get('rule')}: {v.get('detail')}" for v in r["watchdog"]] + [""]
    lines += ["## Timeline", ""]
    for e in events:
        if e["ev"] in ("dialogue",):
            continue
        rest = ", ".join(f"{k} {v}" for k, v in e.items() if k not in ("t", "at", "ev"))
        lines.append(f"- {e['at']} (+{e['t']} s) {e['ev']}{': ' + rest if rest else ''}")
    if r.get("notes"):
        lines += ["", "## Notes", ""] + [f"- {n}" for n in r["notes"]]
    with open(os.path.join(r["dir"], "report.md"), "w", encoding="utf-8") as f:
        f.write("\n".join(lines) + "\n")


def write_session(out, run):
    with open(os.path.join(out, "playtest_report.json"), "w", encoding="utf-8") as f:
        json.dump(run, f, indent=1)
    lines = [f"# Playtest {run['started']} ({run.get('build', '?')})", "",
             "| Mission | Result | Time | Cutscenes | Problems | Marks | Watchdog | Freezes | Guest fought | Guest heard |",
             "|---|---|---|---|---|---|---|---|---|---|"]
    for r in run["missions"]:
        heard = ", ".join(f"{k} {v}" for k, v in sorted((r.get("guestHeard") or {}).items())) or "-"
        lines.append(f"| {r['name']} | {r['result']} | {r.get('secs', 0)} s | {len(r.get('cutscenes', []))} | "
                     f"{len(r.get('problems', []))} | {len(r.get('marks', []))} | {len(r.get('watchdog', []))} | {r.get('freezes', 0)} | "
                     f"{(r.get('guestFight') or {}).get('shots', 0)} shots, {(r.get('guestFight') or {}).get('died', 0)} died | {heard} |")
    for r in run["missions"]:
        for p in r.get("problems", []):
            lines.append(f"- {r['name']} +{p['t']} s: {p['kind']}: {p['detail']}")
    with open(os.path.join(out, "playtest_report.md"), "w", encoding="utf-8") as f:
        f.write("\n".join(lines) + "\n")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--round", type=int, choices=sorted(ROUNDS))
    ap.add_argument("--missions", default="")
    ap.add_argument("--again", action="store_true", help="replay missions already marked done")
    ap.add_argument("--free", action="store_true", help="launch nothing: record until F8 is held")
    ap.add_argument("--plan", action="store_true")
    ap.add_argument("--no-bot", action="store_true")
    ap.add_argument("--passive", action="store_true", help="the bot guest only follows (no shooting)")
    ap.add_argument("--no-deploy", action="store_true")
    ap.add_argument("--keep-on", action="store_true", help="leave the dev bridge on afterwards")
    ap.add_argument("--key", default="f8", choices=sorted(VK))
    ap.add_argument("--marks-only", action="store_true", help="screenshots only on F8 (each one takes focus for ~0.3 s)")
    a = ap.parse_args()

    pr = load_progress()
    todo = plan(a, pr)
    if a.plan:
        for r, ms in sorted(ROUNDS.items()):
            print(f"round {r}: " + ", ".join(f"{m} [{pr['done'][m]['result']}]" if m in pr["done"] else m for m in ms))
        print("next: " + (", ".join(todo) or "nothing left (use --again or --missions)"))
        return 0
    if not a.free and not todo:
        print("nothing left in the plan; use --again, --round N or --missions")
        return 0

    out = os.path.join(b.REPO, ".ingame", time.strftime("%Y%m%d-%H%M%S") + "-playtest")
    os.makedirs(out, exist_ok=True)
    if a.no_deploy:
        b.bridge_on()
        ready = b.wait_ready(30)
    else:
        ready = b.deploy()
    if not ready.get("ok"):
        print("the dev bridge is not answering:", ready)
        return 1
    import story_sweeper as sw
    run = {"started": time.strftime("%Y-%m-%d %H:%M"), "build": ready.get("version"), "missions": []}
    story = b.call("GET", "/mission/story")
    before = story.get("finished") if story.get("ok") else None
    if not a.free:
        if story.get("running"):
            print(f"a mission is running ({story.get('running')}): finish or cancel it first")
            return 1
        run["saveBackups"] = sw.backup_saves(out)
        have = {m["name"]: m for m in story.get("missions", [])}
        skip = [m for m in todo if m in have and not have[m].get("replayable")]
        if skip:
            print("not replayable on this save, left out: " + ", ".join(skip))
        todo = [m for m in todo if m not in skip]
    key = Key(a.key)
    guest = None
    if not a.no_bot:
        import ingame
        ingame.build_bot()
        guest = Guest(out, fight=not a.passive)
        if not guest.alive():
            print("the guest bot did not start")
            return 1
    try:
        if a.free:
            say("recording. F8 = mark, hold F8 = stop")
            run["missions"].append(run_mission("(free)", a, out, 1, key, guest, None))
        else:
            for i, name in enumerate(todo, 1):
                say(f"next: {name} ({i}/{len(todo)}). F8 = start, hold F8 = stop")
                if not wait_tap_or_hold(key):
                    break
                r = run_mission(name, a, out, i, key, guest, before)
                run["missions"].append(r)
                write_session(out, run)
                if r["result"] == "ended":
                    pr["done"][name] = {"result": r["result"], "at": run["started"], "problems": len(r.get("problems", []))}
                    save_progress(pr)
                say(f"{name}: {r['result']}, {len(r.get('problems', []))} problem(s), {len(r.get('marks', []))} mark(s)")
                if r["result"].startswith(("GAME", "bridge")) or r.get("storyBack") is False or key.held:
                    break
    finally:
        if guest is not None:
            guest.quit()
        if not a.keep_on:
            b.bridge_off()
        write_session(out, run)
    print(f"report: {os.path.join(out, 'playtest_report.md')}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
