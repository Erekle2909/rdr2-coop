"""Unified automated test runner for RDR2 Co-op.

    python tools/autotest.py --tier offline          # builds, unit tests, relay tests, 4-player clean + lossy relay sims
    python tools/autotest.py --tier live             # deploy, file reload, status bridge, 3-bot live attach + reconnect
    python tools/autotest.py --tier guest-gauntlet   # scripted 4-player host gauntlet against real RDR2 as Guest
    python tools/autotest.py --tier guest-writhe     # host people at 0% next to RDR2 as Guest: their copies stay alive
"""
import argparse
import hashlib
import heapq
import json
import os
import random
import re
import secrets
import socket
import subprocess
import sys
import tempfile
import threading
import time

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import ingame  # noqa: E402


def run_cmd(cmd, timeout=180):
    t0 = time.time()
    r = subprocess.run(cmd, cwd=REPO, capture_output=True, text=True, timeout=timeout)
    dt = time.time() - t0
    out = (r.stdout or "") + ("\n" + r.stderr if r.stderr else "")
    return r.returncode == 0, dt, out.strip()


def parse_json_summary(text):
    for line in reversed(text.splitlines()):
        if line.startswith("JSON_SUMMARY "):
            try:
                return json.loads(line[len("JSON_SUMMARY "):])
            except json.JSONDecodeError:
                return None
    return None


def record(results, name, ok, dt, detail=""):
    results.append((name, ok, dt, detail))
    status = "PASS" if ok else "FAIL"
    print(f"[{status}] {name:20s} ({dt:5.1f}s) {detail}", flush=True)


class LossyUdpProxy:
    """In-process UDP forwarder injecting random packet loss and jitter between bots and relay.py."""

    def __init__(self, listen_port, target_port, loss=0.05, jitter_ms=(40, 120), seed=42):
        self.listen_port = listen_port
        self.target = ("127.0.0.1", target_port)
        self.loss = loss
        self.jitter_ms = jitter_ms
        self.rng = random.Random(seed)
        self.stop = threading.Event()
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self.sock.bind(("127.0.0.1", listen_port))
        self.sock.settimeout(0.05)
        self.clients = {}  # client_addr -> upstream_sock
        self.queue = []    # (deliver_at, seq, sock, data, dst)
        self.q_seq = 0
        self.q_lock = threading.Lock()
        self.dropped = 0
        self.forwarded = 0
        self.threads = []

    def _enqueue(self, sock, data, dst):
        if self.rng.random() < self.loss:
            self.dropped += 1
            return
        delay = self.rng.uniform(self.jitter_ms[0], self.jitter_ms[1]) / 1000.0
        with self.q_lock:
            self.q_seq += 1
            heapq.heappush(self.queue, (time.monotonic() + delay, self.q_seq, sock, data, dst))

    def _sender_loop(self):
        while not self.stop.is_set():
            now = time.monotonic()
            ready = []
            with self.q_lock:
                while self.queue and self.queue[0][0] <= now:
                    ready.append(heapq.heappop(self.queue))
            for _, _, sock, data, dst in ready:
                try:
                    sock.sendto(data, dst)
                    self.forwarded += 1
                except OSError:
                    pass
            if not ready:
                time.sleep(0.005)

    def _upstream_loop(self, client_addr, up_sock):
        while not self.stop.is_set():
            try:
                data, _ = up_sock.recvfrom(65535)
            except (socket.timeout, ConnectionResetError):
                continue
            except OSError:
                break
            self._enqueue(self.sock, data, client_addr)

    def _listen_loop(self):
        while not self.stop.is_set():
            try:
                data, addr = self.sock.recvfrom(65535)
            except (socket.timeout, ConnectionResetError):
                continue
            except OSError:
                break
            up = self.clients.get(addr)
            if up is None:
                up = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
                up.bind(("127.0.0.1", 0))
                up.settimeout(0.05)
                self.clients[addr] = up
                t = threading.Thread(target=self._upstream_loop, args=(addr, up), daemon=True)
                t.start()
                self.threads.append(t)
            self._enqueue(up, data, self.target)

    def start(self):
        for fn in (self._listen_loop, self._sender_loop):
            t = threading.Thread(target=fn, daemon=True)
            t.start()
            self.threads.append(t)

    def close(self):
        self.stop.set()
        try:
            self.sock.close()
        except OSError:
            pass
        for up in list(self.clients.values()):
            try:
                up.close()
            except OSError:
                pass
        for t in self.threads:
            t.join(timeout=0.5)


def run_4p_relay_sim(lossy=False):
    t0 = time.time()
    dll = os.path.join(REPO, "tools", "bin", "Release", "FakePlayer.dll")
    if not os.path.exists(dll):
        return False, time.time() - t0, "FakePlayer.dll missing"
    pw = secrets.token_hex(12)
    relay_port = 27461 if not lossy else 27463
    bot_port = relay_port if not lossy else 27464
    fd, pw_path = tempfile.mkstemp(prefix="rdr2coop_pw_", suffix=".txt")
    relay = None
    proxy = None
    procs = []
    try:
        with os.fdopen(fd, "w", encoding="utf-8") as f:
            f.write(pw + "\n")
        relay = subprocess.Popen(
            [sys.executable, os.path.join(REPO, "server", "relay.py"),
             "--password-file", pw_path, "--port", str(relay_port), "--bind", "127.0.0.1"],
            cwd=REPO, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True,
        )
        time.sleep(0.8)
        if relay.poll() is not None:
            return False, time.time() - t0, "relay.py exited early"
        if lossy:
            proxy = LossyUdpProxy(bot_port, relay_port, loss=0.05, jitter_ms=(40, 120))
            proxy.start()

        def spawn_bot(role, mode, name, seconds):
            p = subprocess.Popen(
                ["dotnet", dll, "127.0.0.1", str(bot_port), pw, role, mode,
                 "--name", name, "--seconds", str(seconds), "--json"],
                cwd=REPO, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True,
            )
            procs.append(p)
            return p

        host = spawn_bot("owner", "objective", "Host", 16)
        time.sleep(0.7)
        g1 = spawn_bot("partner", "walk", "Gang1", 15)
        g2 = spawn_bot("partner", "walk", "Gang2", 15)
        g3a = spawn_bot("partner", "walk", "Gang3", 5)

        out3a, _ = g3a.communicate(timeout=18)
        time.sleep(3.2)  # allow stale-slot eviction (>2s)
        g3b = spawn_bot("partner", "walk", "Gang3", 6)

        out_h, _ = host.communicate(timeout=22)
        out1, _ = g1.communicate(timeout=22)
        out2, _ = g2.communicate(timeout=22)
        out3b, _ = g3b.communicate(timeout=18)

        s_h = parse_json_summary(out_h)
        s1 = parse_json_summary(out1)
        s2 = parse_json_summary(out2)
        s3a = parse_json_summary(out3a)
        s3b = parse_json_summary(out3b)

        summaries = [("Host", s_h), ("Gang1", s1), ("Gang2", s2), ("Gang3-pre", s3a), ("Gang3-rejoin", s3b)]
        missing = [n for n, s in summaries if not s]
        if missing:
            return False, time.time() - t0, f"missing JSON summary: {', '.join(missing)}"

        all_joined = all(s["joined"] for _, s in summaries)
        hit_4 = max(s["maxRoster"] for _, s in summaries) >= 4
        snaps_ok = all(s["snapshots"] > 0 for n, s in summaries if n != "Host")
        no_drops = all(s["disconnects"] == 0 for _, s in summaries)
        ok = all_joined and hit_4 and snaps_ok and no_drops
        extra = f", dropped={proxy.dropped}/{proxy.forwarded + proxy.dropped}" if proxy else ""
        detail = (f"maxRoster={max(s['maxRoster'] for _, s in summaries)}, "
                  f"snaps=[G1:{s1['snapshots']},G2:{s2['snapshots']},G3a:{s3a['snapshots']},G3b:{s3b['snapshots']}], "
                  f"invites=[G1:{s1['partyInvites']},G2:{s2['partyInvites']}]{extra}")
        return ok, time.time() - t0, detail
    except subprocess.TimeoutExpired:
        return False, time.time() - t0, "bot timed out waiting for clean exit"
    finally:
        for p in procs:
            if p.poll() is None:
                p.kill()
        if proxy is not None:
            proxy.close()
        if relay is not None and relay.poll() is None:
            relay.terminate()
            try:
                relay.wait(3)
            except subprocess.TimeoutExpired:
                relay.kill()
        if os.path.exists(pw_path):
            try:
                os.remove(pw_path)
            except OSError:
                pass


def tier_offline():
    results = []
    steps = [
        ("build-net9", ["dotnet", "build", "src/RDR2Coop.csproj", "-c", "Release", "-f", "net9.0", "-nologo", "-v", "q"]),
        ("build-net48", ["dotnet", "build", "src/RDR2Coop.csproj", "-c", "Release", "-f", "net48", "-nologo", "-v", "q"]),
        ("build-core", ["dotnet", "build", "api/Core/RDR2Coop.Core.csproj", "-c", "Release", "-nologo", "-v", "q"]),
        ("core-tests", ["dotnet", "run", "--project", "api/CoreTests/CoreTests.csproj", "-c", "Release", "--no-launch-profile"]),
        ("net-tests", ["dotnet", "run", "--project", "tests/NetTests.csproj", "-c", "Release", "--no-launch-profile"]),
        ("relay-tests", [sys.executable, "server/test_relay.py"]),
        ("mudtown-checks", [sys.executable, "-m", "unittest", "discover", "-s", "tools", "-p", "test_mud*.py"]),
        ("freight-check", [sys.executable, "tools/test_winter4_freight_check.py"]),
        ("winter2-pursuit-check", [sys.executable, "tools/test_winter2_pursuit_check.py"]),
        ("replay-controls", [sys.executable, "-m", "unittest", "discover", "-s", "tools", "-p", "test_replay_*.py"]),
        ("guest-rabbit-carry", [sys.executable, "tools/test_guest_stow_check.py"]),
        ("rendered-bow-check", [sys.executable, "tools/test_rendered_bow.py"]),
        ("build-fakeplayer", ["dotnet", "build", "tools/FakePlayer.csproj", "-c", "Release", "-o", "tools/bin/Release", "-nologo", "-v", "q"]),
    ]
    for name, cmd in steps:
        ok, dt, out = run_cmd(cmd)
        last = out.splitlines()[-1] if out else ""
        if not ok and out:
            last = " | ".join(out.splitlines()[-3:])[:220]
        record(results, name, ok, dt, last[:140])

    if all(ok for n, ok, _, _ in results if n == "build-fakeplayer"):
        ok, dt, out = run_cmd([sys.executable, "tools/test_rendered_rabbit.py"])
        record(results, "rendered-rabbit-check", ok, dt, out.strip().splitlines()[-1] if out.strip() else "")
        ok, dt, out = run_cmd([sys.executable, "tools/test_bot_control.py"])
        record(results, "bot-control", ok, dt, out.strip().splitlines()[-1] if out.strip() else "")
        ok, dt, out = run_cmd([sys.executable, "tools/test_mission_relay.py"])
        record(results, "mission-relay", ok, dt, out.strip().splitlines()[-1] if out.strip() else "")
        ok, dt, out = run_cmd([sys.executable, "tools/test_carry_relay.py"])
        record(results, "carry-relay", ok, dt, out.strip().splitlines()[-1] if out.strip() else "")
        ok, dt, detail = run_4p_relay_sim(lossy=False)
        record(results, "sim-4p-relay", ok, dt, detail)
        ok_l, dt_l, detail_l = run_4p_relay_sim(lossy=True)
        record(results, "sim-4p-lossy", ok_l, dt_l, detail_l)
    else:
        record(results, "sim-4p-relay", False, 0.0, "skipped: build-fakeplayer failed")
        record(results, "sim-4p-lossy", False, 0.0, "skipped: build-fakeplayer failed")
    return results


def ini_sha256_full():
    h = hashlib.sha256()
    with open(ingame.INI, "rb") as f:
        h.update(f.read())
    return h.hexdigest()


def ini_sha256_prefix():
    return ini_sha256_full()[:16]


def patch_ini_text(text, overrides):
    """Apply {(section, key): value} overrides to INI text while preserving comments and formatting."""
    lines = text.splitlines(keepends=True)
    cur = None
    seen = set()
    out = []
    for line in lines:
        s = line.strip()
        if s.startswith("[") and s.endswith("]"):
            cur = s[1:-1]
            out.append(line)
            continue
        if cur and "=" in s and not s.startswith(";"):
            k = s.split("=", 1)[0].strip()
            for (sec, key), val in overrides.items():
                if sec.lower() == cur.lower() and key.lower() == k.lower():
                    nl = "\r\n" if line.endswith("\r\n") else "\n"
                    out.append(f"{k} = {val}{nl}")
                    seen.add((sec.lower(), key.lower()))
                    break
            else:
                out.append(line)
        else:
            out.append(line)
    # Append any missing keys under their sections
    missing = [((sec, key), val) for (sec, key), val in overrides.items() if (sec.lower(), key.lower()) not in seen]
    if missing:
        by_sec = {}
        for (sec, key), val in missing:
            by_sec.setdefault(sec, []).append((key, val))
        for sec, items in by_sec.items():
            out.append(f"\r\n[{sec}]\r\n")
            for key, val in items:
                out.append(f"{key} = {val}\r\n")
    return "".join(out)


def poll_status_bridge(timeout=2.5):
    if os.path.exists(ingame.STATUS_FILE):
        try:
            os.remove(ingame.STATUS_FILE)
        except OSError:
            pass
    try:
        with open(ingame.CMD_FILE, "w", encoding="utf-8") as f:
            f.write("status\n")
    except OSError:
        return None
    deadline = time.time() + timeout
    while time.time() < deadline:
        if os.path.exists(ingame.STATUS_FILE):
            try:
                with open(ingame.STATUS_FILE, "r", encoding="utf-8") as sf:
                    return json.load(sf)
            except (OSError, json.JSONDecodeError):
                pass
        time.sleep(0.2)
    return None


def tier_guest_gauntlet(expect_ini_prefix=None):
    """Run scripted 4-player host gauntlet against live RDR2 as Guest, with guaranteed INI restore."""
    results = []
    dll = os.path.join(REPO, "tools", "bin", "Release", "FakePlayer.dll")
    if not os.path.exists(dll):
        record(results, "fakeplayer-present", False, 0.0, "FakePlayer.dll missing; run --tier offline first")
        return results

    with open(ingame.INI, "rb") as f:
        orig_ini_bytes = f.read()
    orig_sha = hashlib.sha256(orig_ini_bytes).hexdigest()
    ok_pre = (orig_sha[:16] == expect_ini_prefix.lower()) if expect_ini_prefix else True
    record(results, "ini-backup", ok_pre, 0.0, f"sha256={orig_sha[:16]}")

    password = ingame.ini_value("Coop", "Password") or secrets.token_hex(8)
    port = "27461"
    fd, pw_path = tempfile.mkstemp(prefix="rdr2coop_gauntlet_pw_", suffix=".txt")
    relay = None
    procs = []
    mod_lines = []
    try:
        with os.fdopen(fd, "w", encoding="utf-8") as f:
            f.write(password + "\n")
        relay = subprocess.Popen(
            [sys.executable, os.path.join(REPO, "server", "relay.py"),
             "--password-file", pw_path, "--port", port, "--bind", "127.0.0.1"],
            cwd=REPO, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True,
        )
        time.sleep(0.8)

        # Start scripted Host + Gang2 + Gang3 BEFORE reloading RDR2 so RDR2 joins as Guest.
        def spawn_g(role, mode, name, seconds):
            p = subprocess.Popen(
                ["dotnet", dll, "127.0.0.1", port, password, role, mode,
                 "--name", name, "--seconds", str(seconds), "--json"],
                cwd=REPO, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True,
            )
            procs.append(p)
            return p

        host = spawn_g("owner", "gauntlet", "Host", 135)
        time.sleep(0.6)
        g2 = spawn_g("partner", "walk", "Gang2", 133)
        g3 = spawn_g("partner", "walk", "Gang3", 133)

        # Temporarily point RDR2 at 127.0.0.1:27461 as Guest with HostWorld=No.
        patched = patch_ini_text(orig_ini_bytes.decode("utf-8", errors="replace"), {
            ("Coop", "RunServer"): "No",
            ("Coop", "Server"): "127.0.0.1",
            ("Coop", "Port"): port,
            ("Gameplay", "HostWorld"): "No",
        })
        with open(ingame.INI, "w", encoding="utf-8", newline="") as f:
            f.write(patched)

        core_tail = ingame.LogTail(ingame.CORE_LOG)
        mod_tail = ingame.LogTail(ingame.MOD_LOG)

        # Trigger file reload (or wait up to 90s for user Ctrl+Shift+R).
        t0 = time.time()
        try:
            with open(ingame.RELOAD_TRIGGER, "w", encoding="utf-8") as f:
                f.write("reload\n")
        except OSError:
            pass
        print("Waiting up to 90s for RDR2 reload (Ctrl+Shift+R)...", flush=True)
        reloaded = core_tail.wait_for(r"Started script RDR2Coop\.Mod\.CoopScript", 90)
        record(results, "guest-reload", bool(reloaded), time.time() - t0,
               "reloaded into guest mode" if reloaded else "timed out waiting 90s for reload")

        # Poll TestBridge status periodically while gauntlet runs (~34s).
        statuses = []
        deadline = time.time() + 34.0
        while time.time() < deadline:
            st = poll_status_bridge(timeout=2.0)
            if st:
                statuses.append(st)
            mod_lines.extend(mod_tail.new())
            time.sleep(1.5)

        for p in procs:
            if p.poll() is None:
                p.terminate()
        out_h, _ = host.communicate(timeout=10)
        out_2, _ = g2.communicate(timeout=10)
        out_3, _ = g3.communicate(timeout=10)
        mod_lines.extend(mod_tail.new())

        joined = any("joined 127.0.0.1:27461" in l and "host 1" in l for l in mod_lines) or ("real guest detected" in out_h)
        dlg_ok = any("dialogue:" in l and "BRT2_intro1" in l for l in mod_lines)
        obj_ok = any("objectives:" in l for l in mod_lines)
        cut_ok = any("cutscene:" in l and "BRT2_INT" in l for l in mod_lines)
        tp_ok = any("reward" in l.lower() or "1500" in l or "party:" in l for l in mod_lines) and ("gauntlet stage 4" in out_h)
        wreck_ok = any("vehicle 101 " in l and "exploded copy" in l for l in mod_lines)
        cast_ok = any("cutscene: waited" in l and "BRT2_INT" in l for l in mod_lines) or any("BRT2_INT" in l and "parts given" in l for l in mod_lines)
        errs = [l for l in mod_lines if re.search(r"(?i)exception|tick failed", l)]

        record(results, "guest-join", joined, 0.0, f"statuses={len(statuses)}")
        record(results, "stage1-dialogue", dlg_ok, 0.0, "BRT2_intro1 on guest")
        record(results, "stage2-objectives", obj_ok, 0.0, "moving objective on guest")
        record(results, "stage3-cutscene", cut_ok, 0.0, "BRT2_INT on guest")
        record(results, "stage4-tp-reward", tp_ok, 0.0, "Horseshoe tp + $1500 reward")
        record(results, "wreck-copy", wreck_ok, 0.0, "coach3 arrives wrecked (no copy), whole, then exploded once")
        record(results, "cutscene-cast-wait", cast_ok, 0.0, "guest waited for the cast before making BRT2_INT")
        record(results, "bumps-applied", len(bump_lines) >= 3, 0.0, f"{bumps} bumps asked, {len(bump_lines)} logged")
        record(results, "live-log-clean", not errs, 0.0, errs[0][:120] if errs else f"0 errors in {len(mod_lines)} lines")
    finally:
        for p in procs:
            if p.poll() is None:
                p.kill()
        if relay is not None and relay.poll() is None:
            relay.terminate()
            try:
                relay.wait(3)
            except subprocess.TimeoutExpired:
                relay.kill()
        if os.path.exists(pw_path):
            try:
                os.remove(pw_path)
            except OSError:
                pass
        if os.path.exists(ingame.RELOAD_TRIGGER):
            try:
                os.remove(ingame.RELOAD_TRIGGER)
            except OSError:
                pass
        # ALWAYS restore exact original RDR2Coop.ini bytes and verify sha256!
        with open(ingame.INI, "wb") as f:
            f.write(orig_ini_bytes)
        restored_sha = ini_sha256_full()
        record(results, "ini-restored", restored_sha == orig_sha, 0.0, f"sha256={restored_sha[:16]} exact={restored_sha == orig_sha}")
        try:
            with open(ingame.RELOAD_TRIGGER, "w", encoding="utf-8") as f:
                f.write("reload\n")
        except OSError:
            pass
    return results


def tier_guest_writhe(expect_ini_prefix=None, watch_s=60.0):
    """Copies of host people living at 0% (writhing) next to RDR2 as Guest: they must not keep dying on the guest's side.
    FakePlayer hosts (mode writhe): copy 1 down and limp, 2 standing, 3 limp 5 m up (dropped again and again), 4 healthy.
    Restores RDR2Coop.ini byte for byte at the end."""
    results = []
    dll = os.path.join(REPO, "tools", "bin", "Release", "FakePlayer.dll")
    if not os.path.exists(dll):
        record(results, "fakeplayer-present", False, 0.0, "FakePlayer.dll missing; run --tier offline first")
        return results

    with open(ingame.INI, "rb") as f:
        orig_ini_bytes = f.read()
    orig_sha = hashlib.sha256(orig_ini_bytes).hexdigest()
    ok_pre = (orig_sha[:16] == expect_ini_prefix.lower()) if expect_ini_prefix else True
    record(results, "ini-backup", ok_pre, 0.0, f"sha256={orig_sha[:16]}")

    password = ingame.ini_value("Coop", "Password") or secrets.token_hex(8)
    port = "27461"
    fd, pw_path = tempfile.mkstemp(prefix="rdr2coop_writhe_pw_", suffix=".txt")
    relay = None
    host = None
    mod_lines = []
    try:
        with os.fdopen(fd, "w", encoding="utf-8") as f:
            f.write(password + "\n")
        relay = subprocess.Popen(
            [sys.executable, os.path.join(REPO, "server", "relay.py"),
             "--password-file", pw_path, "--port", port, "--bind", "127.0.0.1"],
            cwd=REPO, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True,
        )
        time.sleep(0.8)
        os.remove(pw_path)   # the relay has read it
        host = subprocess.Popen(
            ["dotnet", dll, "127.0.0.1", port, password, "owner", "writhe",
             "--name", "Host", "--seconds", str(int(watch_s) + 100), "--json"],
            cwd=REPO, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True,
        )
        time.sleep(0.6)
        patched = patch_ini_text(orig_ini_bytes.decode("utf-8", errors="replace"), {
            ("Coop", "RunServer"): "No",
            ("Coop", "Server"): "127.0.0.1",
            ("Coop", "Port"): port,
            ("Gameplay", "HostWorld"): "No",
        })
        with open(ingame.INI, "w", encoding="utf-8", newline="") as f:
            f.write(patched)

        core_tail = ingame.LogTail(ingame.CORE_LOG)
        mod_tail = ingame.LogTail(ingame.MOD_LOG)
        t0 = time.time()
        try:
            with open(ingame.RELOAD_TRIGGER, "w", encoding="utf-8") as f:
                f.write("reload\n")
        except OSError:
            pass
        print("Waiting up to 90s for RDR2 reload (Ctrl+Shift+R)...", flush=True)
        reloaded = core_tail.wait_for(r"Started script RDR2Coop\.Mod\.CoopScript", 90)
        record(results, "guest-reload", bool(reloaded), time.time() - t0,
               "reloaded into guest mode" if reloaded else "timed out waiting 90s for reload")

        # Once the 4 copies are here: a small knock from nobody every 5 s (test bridge "bump"), as a fight or a
        # short fall does on the guest's side. Held at 1 health a copy dies of it; held at 5% it shouldn't.
        deadline = time.time() + watch_s
        next_bump = 0.0
        bumps = 0
        while time.time() < deadline:
            mod_lines.extend(mod_tail.new())
            made = any(re.search(r"people: [4-9]\d* copies of the owner's", l) for l in mod_lines)
            if made and time.time() >= next_bump:
                next_bump = time.time() + 5.0
                bumps += 1
                try:
                    with open(ingame.CMD_FILE, "w", encoding="utf-8") as f:
                        f.write("bump 50\n")
                except OSError:
                    pass
            time.sleep(1.0)
        if host.poll() is None:
            host.terminate()
        out_h, _ = host.communicate(timeout=10)
        mod_lines.extend(mod_tail.new())

        joined = any("joined 127.0.0.1:" + port in l for l in mod_lines)
        placed = "writhe:" in out_h
        died = [l for l in mod_lines if re.search(r"copy [1-4] died in our game but not in the owner's", l)]
        fresh = [l for l in died if "respawns at the owner's spot" in l]
        by_copy = {i: sum(1 for l in died if f"copy {i} died" in l) for i in range(1, 5)}
        errs = [l for l in mod_lines if re.search(r"(?i)exception|tick failed", l)]
        bump_lines = [l for l in mod_lines if "test bridge: bump" in l]
        for l in bump_lines[:4]:
            print("  bump:", l.strip()[:300], flush=True)
        for l in died[:12]:
            print("  died:", l.strip()[:300], flush=True)

        record(results, "guest-join", joined, 0.0, "joined the bot host")
        record(results, "people-placed", placed, 0.0, "3 at 0% + 1 healthy by the guest")
        counts = [int(m.group(1)) for l in mod_lines for m in [re.search(r"people: (\d+) copies of the owner's", l)] if m]
        record(results, "copies-made", bool(counts) and max(counts) >= 4, 0.0,
               f"most people copies at once: {max(counts) if counts else 0} (need 4)")
        record(results, "writhing-copies-stay-alive", bool(counts) and max(counts) >= 4 and len(died) <= 2, 0.0,
               f"{len(died)} own deaths in {watch_s:.0f} s by copy {by_copy}, {len(fresh)} fresh respawns")
        record(results, "live-log-clean", not errs, 0.0, errs[0][:120] if errs else f"0 errors in {len(mod_lines)} lines")
    finally:
        if host is not None and host.poll() is None:
            host.kill()
        if relay is not None and relay.poll() is None:
            relay.terminate()
            try:
                relay.wait(3)
            except subprocess.TimeoutExpired:
                relay.kill()
        if os.path.exists(pw_path):
            try:
                os.remove(pw_path)
            except OSError:
                pass
        if os.path.exists(ingame.RELOAD_TRIGGER):
            try:
                os.remove(ingame.RELOAD_TRIGGER)
            except OSError:
                pass
        with open(ingame.INI, "wb") as f:
            f.write(orig_ini_bytes)
        restored_sha = ini_sha256_full()
        record(results, "ini-restored", restored_sha == orig_sha, 0.0, f"sha256={restored_sha[:16]} exact={restored_sha == orig_sha}")
        try:
            with open(ingame.RELOAD_TRIGGER, "w", encoding="utf-8") as f:
                f.write("reload\n")
        except OSError:
            pass
    return results


def tier_live(no_deploy=False, expect_ini_prefix=None):
    results = []
    t0 = time.time()
    p0 = ini_sha256_prefix()
    ok_pre = (p0 == expect_ini_prefix.lower()) if expect_ini_prefix else bool(p0)
    record(results, "ini-hash-before", ok_pre, time.time() - t0, f"sha256={p0}")

    if not no_deploy:
        t0 = time.time()
        try:
            ingame.deploy()
            record(results, "deploy-reload", True, time.time() - t0, "deployed + reloaded")
        except BaseException as e:
            record(results, "deploy-reload", False, time.time() - t0, str(e))

    # Query status via TestBridge (scripts\RDR2Coop.cmd -> scripts\RDR2Coop.status.json)
    t0 = time.time()
    if os.path.exists(ingame.STATUS_FILE):
        try:
            os.remove(ingame.STATUS_FILE)
        except OSError:
            pass
    try:
        with open(ingame.CMD_FILE, "w", encoding="utf-8") as f:
            f.write("status\n")
        deadline = time.time() + 5.0
        status_obj = None
        while time.time() < deadline:
            if os.path.exists(ingame.STATUS_FILE):
                try:
                    with open(ingame.STATUS_FILE, "r", encoding="utf-8") as sf:
                        status_obj = json.load(sf)
                    break
                except (OSError, json.JSONDecodeError):
                    pass
            time.sleep(0.2)
        if status_obj:
            dlg = status_obj.get("dialogue") or {}
            dlg_s = dlg.get("root") if isinstance(dlg, dict) else dlg
            detail = (f"mission={status_obj.get('mission')}, players={status_obj.get('playerCount')}, "
                      f"role={status_obj.get('role')}, dialogue={dlg_s}")
            record(results, "status-bridge", True, time.time() - t0, detail)
        else:
            record(results, "status-bridge", False, time.time() - t0, "no status.json within 5s")
    except OSError as e:
        record(results, "status-bridge", False, time.time() - t0, str(e))

    # 3-bot live attach + reconnect against 127.0.0.1:27460
    t0 = time.time()
    server = ingame.ini_value("Coop", "Server") or "127.0.0.1"
    port = ingame.ini_value("Coop", "Port") or "27460"
    password = ingame.ini_value("Coop", "Password") or ""
    dll = os.path.join(REPO, "tools", "bin", "Release", "FakePlayer.dll")
    tail = ingame.LogTail(ingame.MOD_LOG)
    procs = []
    try:
        def spawn_live(name, model, seconds):
            p = subprocess.Popen(
                ["dotnet", dll, server, port, password, "partner", "walk", model,
                 "--name", name, "--seconds", str(seconds), "--json"],
                cwd=REPO, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True,
            )
            procs.append(p)
            return p

        g1 = spawn_live("Gang1", "cs_charlessmith", 22)
        g2 = spawn_live("Gang2", "cs_johnmarston", 22)
        g3a = spawn_live("Gang3", "cs_javierescuella", 10)
        out3a, _ = g3a.communicate(timeout=20)
        time.sleep(3.0)
        g3b = spawn_live("Gang3", "cs_javierescuella", 9)
        out1, _ = g1.communicate(timeout=30)
        out2, _ = g2.communicate(timeout=30)
        out3b, _ = g3b.communicate(timeout=20)

        s1, s2, s3a, s3b = map(parse_json_summary, (out1, out2, out3a, out3b))
        ok_bots = all(s and s["joined"] and s["snapshots"] > 0 and s["disconnects"] == 0 for s in (s1, s2, s3a, s3b))
        detail = (f"snaps=[G1:{s1['snapshots'] if s1 else -1},G2:{s2['snapshots'] if s2 else -1},"
                  f"G3a:{s3a['snapshots'] if s3a else -1},G3b:{s3b['snapshots'] if s3b else -1}]")
        record(results, "live-4p-attach", ok_bots, time.time() - t0, detail)
    finally:
        for p in procs:
            if p.poll() is None:
                p.kill()

    t0 = time.time()
    lines = tail.new()
    errs = [l for l in lines if re.search(r"(?i)exception|tick failed", l)]
    record(results, "live-log-clean", not errs, time.time() - t0, errs[0][:120] if errs else f"0 errors in {len(lines)} lines")

    t0 = time.time()
    p1 = ini_sha256_prefix()
    ok_post = (p1 == p0) and (not expect_ini_prefix or p1 == expect_ini_prefix.lower())
    record(results, "ini-hash-after", ok_post, time.time() - t0, f"sha256={p1} (unchanged={p1 == p0})")
    return results


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--tier", choices=["offline", "live", "guest-gauntlet", "guest-writhe"], default="offline")
    ap.add_argument("--no-deploy", action="store_true")
    ap.add_argument("--expect-ini-prefix", default=None)
    a = ap.parse_args()
    if a.tier == "offline":
        results = tier_offline()
    elif a.tier == "live":
        results = tier_live(no_deploy=a.no_deploy, expect_ini_prefix=a.expect_ini_prefix)
    elif a.tier == "guest-writhe":
        results = tier_guest_writhe(expect_ini_prefix=a.expect_ini_prefix)
    else:
        results = tier_guest_gauntlet(expect_ini_prefix=a.expect_ini_prefix)
    passed = sum(1 for _, ok, _, _ in results if ok)
    total = len(results)
    print(f"\nSCORECARD ({a.tier}): {passed}/{total} PASSED", flush=True)
    return 0 if passed == total else 1


if __name__ == "__main__":
    sys.exit(main())
