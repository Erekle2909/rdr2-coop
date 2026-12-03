"""Live-driven bots (FakePlayer --control-stdin) against the running game, and the step-2 soak:
two bots join, fight hostiles beside our player, one goes down and the other revives it, one drops
and reconnects, and the watchdog must stay quiet.

    python tools/bots_live.py soak [--secs 60] [--no-deploy]
    python tools/bots_live.py shell              # one bot, commands typed as JSON lines (manual poking)

As a library: Bot(name).send({"cmd": "move", "x": 1, "y": 2}); bot.wait_for("arrived", 10); bot.events.
The game must host ([Coop] RunServer=Yes); its port and password come from the settings file, read here
and never printed. Artifacts go to .ingame/<time>-bots/.
"""
import argparse
import json
import os
import queue
import subprocess
import sys
import threading
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import rdr2_mcp as b  # noqa: E402

BOT_DLL = os.path.join(b.REPO, "tools", "bin", "Release", "FakePlayer.dll")


def server_args():
    import ingame
    port = ingame.ini_value("Coop", "Port") or "27460"
    password = ingame.ini_value("Coop", "Password") or ""
    return "127.0.0.1", port, password


class Bot:
    def __init__(self, name, model="cs_charlessmith", role="partner", log_dir=None, server=None):
        host, port, password = server or server_args()
        self.name = name
        self.events = []
        self._q = queue.Queue()
        self._log = open(os.path.join(log_dir, name + ".jsonl"), "w", encoding="utf-8") if log_dir else None
        self.p = subprocess.Popen(["dotnet", BOT_DLL, host, str(port), password, role, "--control-stdin", "--name", name, "--model", model],
                                  cwd=b.REPO, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, bufsize=1)
        threading.Thread(target=self._read, daemon=True).start()

    def _read(self):
        for line in self.p.stdout:
            line = line.strip()
            if self._log:
                self._log.write(line + "\n")
                self._log.flush()
            try:
                ev = json.loads(line)
            except ValueError:
                ev = {"ev": "text", "text": line}
            self.events.append(ev)
            self._q.put(ev)

    def send(self, cmd):
        self.p.stdin.write(json.dumps(cmd) + "\n")
        self.p.stdin.flush()

    def wait_for(self, ev, timeout, pred=None, since=0):
        """The first event named ev (and matching pred) at or after index since, waiting up to timeout seconds."""
        deadline = time.time() + timeout
        i = since
        while True:
            while i < len(self.events):
                e = self.events[i]
                i += 1
                if e.get("ev") == ev and (pred is None or pred(e)):
                    return e
            if time.time() >= deadline:
                return None
            time.sleep(0.05)

    def count(self, ev, pred=None):
        return sum(1 for e in self.events if e.get("ev") == ev and (pred is None or pred(e)))

    def quit(self):
        try:
            self.send({"cmd": "quit"})
            self.p.wait(5)
        except Exception:  # noqa: BLE001
            self.p.kill()
        if self._log:
            self._log.close()


def soak(a):
    out = os.path.join(b.REPO, ".ingame", time.strftime("%Y%m%d-%H%M%S") + "-bots")
    os.makedirs(out, exist_ok=True)
    results = []

    def check(name, ok, detail=""):
        results.append((name, bool(ok), detail))
        print(("PASS " if ok else "FAIL ") + name + (f": {detail}" if detail else ""), flush=True)

    def save(name, data):
        with open(os.path.join(out, name + ".json"), "w", encoding="utf-8") as f:
            json.dump(data, f, indent=1)
        return data

    import ingame
    ingame.build_bot()
    if a.no_deploy:
        b.bridge_on()
        ready = b.wait_ready(30)
    else:
        ready = b.deploy()
    check("bridge answers", ready.get("ok"), json.dumps(ready))
    if not ready.get("ok"):
        return 1
    b.call("POST", "/world/clear")
    b.call("POST", "/world/env", {"godmode": "1", "heal": "1", "hour": "13"})

    bots = [Bot("Bot1", log_dir=out), Bot("Bot2", model="cs_javierescuella", log_dir=out)]
    try:
        for bot in bots:
            check(f"{bot.name} joined", bot.wait_for("joined", 20), "")
        time.sleep(3)   # positions flow, puppets appear
        b.call("POST", "/watchdog", {"reset": "1"})
        net = save("net-start", b.call("GET", "/net"))
        check("game sees both bots", len(net.get("roster", [])) >= 3, f"{len(net.get('roster', []))} in roster")

        spawn = save("spawn", b.call("POST", "/world/spawn", {"kind": "gang", "count": 3, "dist": 20, "hostile": 1, "accuracy": 5}))
        hostiles = spawn.get("spawned", [])
        check("3 hostiles spawned", len(hostiles) == 3, json.dumps(spawn))
        b.call("POST", "/act/combat", {"action": "hostiles", "ms": int(a.secs * 1000)})

        start = time.time()
        stage = 0
        shots = 0
        while time.time() - start < a.secs:
            t = time.time() - start
            if int(t) % 2 == 0:
                for bot in bots:
                    bot.send({"cmd": "shoot", "target": "hostile", "damage": 25})
                    shots += 1
            if stage == 0 and t >= a.secs * 0.35:
                stage = 1
                bots[1].send({"cmd": "down"})
                print("Bot2 goes down", flush=True)
            if stage == 1 and t >= a.secs * 0.5:
                stage = 2
                bid = next((e["id"] for e in bots[1].events if e.get("ev") == "joined"), 0)
                bots[0].send({"cmd": "revive", "player": bid})
                bots[1].send({"cmd": "up"})
                print(f"Bot1 revives Bot2 (player {bid})", flush=True)
            if stage == 2 and t >= a.secs * 0.65:
                stage = 3
                bots[0].send({"cmd": "disconnect"})
                print("Bot1 drops", flush=True)
            if stage == 3 and t >= a.secs * 0.75:
                stage = 4
                bots[0].send({"cmd": "reconnect"})
                print("Bot1 reconnects", flush=True)
            if int(t) % 10 == 0:
                try:
                    b.shot(os.path.join(out, f"t{int(t):03d}.png"))
                except BaseException as e:  # noqa: BLE001
                    print("screenshot failed:", e)
            time.sleep(1)

        check("Bot1 back after reconnect", bots[0].count("joined") >= 2, f"{bots[0].count('joined')} joins")
        check("Bot2 revived message went out", bots[0].count("revived") >= 1)
        hit_ok = sum(bot.count("shot") for bot in bots)
        check("bots landed shots on the game's NPCs", hit_ok > 0, f"{hit_ok} shots sent")
        errors = [e for bot in bots for e in bot.events if e.get("ev") == "error"]
        save("bot-errors", errors)
        net = save("net-end", b.call("GET", "/net"))
        check("both bots in the game's roster at the end", len(net.get("roster", [])) >= 3, f"{len(net.get('roster', []))} in roster")
        wd = save("watchdog", b.call("GET", "/watchdog"))
        check("zero watchdog alerts", wd.get("ok") and wd.get("total", 1) == 0, json.dumps(wd.get("violations", [])))
        save("nearby-end", b.call("GET", "/nearby", {"radius": 80}))
        save("log", b.call("GET", "/log", {"max": 300}))
        notices = {}
        for bot in bots:
            for e in bot.events:
                if e.get("ev") == "notice":
                    notices[e["kind"]] = notices.get(e["kind"], 0) + 1
        print("notices the bots heard:", json.dumps(notices))
    finally:
        for bot in bots:
            bot.quit()
        b.call("POST", "/act/combat", {"action": "stop"})
        b.call("POST", "/world/clear")
        b.call("POST", "/world/env", {"godmode": "0", "clearWanted": "1"})
        if not a.keep_on:
            b.bridge_off()
    failed = [r for r in results if not r[1]]
    with open(os.path.join(out, "report.txt"), "w", encoding="utf-8") as f:
        for name, ok, detail in results:
            f.write(("PASS " if ok else "FAIL ") + name + (f": {detail}" if detail else "") + "\n")
    print(f"{len(results) - len(failed)}/{len(results)} checks passed; artifacts in {out}")
    return 1 if failed else 0


def shell(a):
    import ingame
    ingame.build_bot()
    bot = Bot("Bot1")
    threading.Thread(target=lambda: [print(json.dumps(e)) for e in iter(bot._q.get, None)], daemon=True).start()
    try:
        for line in sys.stdin:
            if line.strip():
                bot.p.stdin.write(line.strip() + "\n")
                bot.p.stdin.flush()
    finally:
        bot.quit()
    return 0


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("what", choices=["soak", "shell"])
    ap.add_argument("--secs", type=float, default=60)
    ap.add_argument("--no-deploy", action="store_true")
    ap.add_argument("--keep-on", action="store_true")
    a = ap.parse_args()
    return soak(a) if a.what == "soak" else shell(a)


if __name__ == "__main__":
    sys.exit(main())
