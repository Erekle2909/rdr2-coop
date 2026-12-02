"""Unified automated test runner for RDR2 Co-op.

    python tools/autotest.py --tier offline   # builds, unit tests, relay tests, 4-player local relay sim
    python tools/autotest.py --tier live      # deploy, file reload, status bridge, 3-bot live attach + reconnect
"""
import argparse
import hashlib
import json
import os
import re
import secrets
import subprocess
import sys
import tempfile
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


def run_4p_relay_sim():
    t0 = time.time()
    dll = os.path.join(REPO, "tools", "bin", "Release", "FakePlayer.dll")
    if not os.path.exists(dll):
        return False, time.time() - t0, "FakePlayer.dll missing"
    pw = secrets.token_hex(12)
    port = "27461"
    fd, pw_path = tempfile.mkstemp(prefix="rdr2coop_pw_", suffix=".txt")
    relay = None
    procs = []
    try:
        with os.fdopen(fd, "w", encoding="utf-8") as f:
            f.write(pw + "\n")
        relay = subprocess.Popen(
            [sys.executable, os.path.join(REPO, "server", "relay.py"),
             "--password-file", pw_path, "--port", port, "--bind", "127.0.0.1"],
            cwd=REPO, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True,
        )
        time.sleep(0.8)
        if relay.poll() is not None:
            return False, time.time() - t0, "relay.py exited early"

        def spawn_bot(role, mode, name, seconds):
            p = subprocess.Popen(
                ["dotnet", dll, "127.0.0.1", port, pw, role, mode,
                 "--name", name, "--seconds", str(seconds), "--json"],
                cwd=REPO, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True,
            )
            procs.append(p)
            return p

        host = spawn_bot("owner", "objective", "Host", 15)
        time.sleep(0.6)
        g1 = spawn_bot("partner", "walk", "Gang1", 14)
        g2 = spawn_bot("partner", "walk", "Gang2", 14)
        g3a = spawn_bot("partner", "walk", "Gang3", 5)

        out3a, _ = g3a.communicate(timeout=15)
        time.sleep(3.0)  # allow stale-slot eviction (>2s)
        g3b = spawn_bot("partner", "walk", "Gang3", 6)

        out_h, _ = host.communicate(timeout=20)
        out1, _ = g1.communicate(timeout=20)
        out2, _ = g2.communicate(timeout=20)
        out3b, _ = g3b.communicate(timeout=15)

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
        detail = (f"maxRoster={max(s['maxRoster'] for _, s in summaries)}, "
                  f"snaps=[G1:{s1['snapshots']},G2:{s2['snapshots']},G3a:{s3a['snapshots']},G3b:{s3b['snapshots']}], "
                  f"invites=[G1:{s1['partyInvites']},G2:{s2['partyInvites']}]")
        return ok, time.time() - t0, detail
    except subprocess.TimeoutExpired:
        return False, time.time() - t0, "bot timed out waiting for clean exit"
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


def tier_offline():
    results = []
    steps = [
        ("build-net9", ["dotnet", "build", "src/RDR2Coop.csproj", "-c", "Release", "-f", "net9.0", "-nologo", "-v", "q"]),
        ("build-net48", ["dotnet", "build", "src/RDR2Coop.csproj", "-c", "Release", "-f", "net48", "-nologo", "-v", "q"]),
        ("build-core", ["dotnet", "build", "api/Core/RDR2Coop.Core.csproj", "-c", "Release", "-nologo", "-v", "q"]),
        ("core-tests", ["dotnet", "run", "--project", "api/CoreTests/CoreTests.csproj", "-c", "Release", "--no-launch-profile"]),
        ("net-tests", ["dotnet", "run", "--project", "tests/NetTests.csproj", "-c", "Release", "--no-launch-profile"]),
        ("relay-tests", [sys.executable, "server/test_relay.py"]),
        ("build-fakeplayer", ["dotnet", "build", "build/FakePlayer.csproj", "-c", "Release", "-o", "tools/bin/Release", "-nologo", "-v", "q"]),
    ]
    for name, cmd in steps:
        ok, dt, out = run_cmd(cmd)
        last = out.splitlines()[-1] if out else ""
        if not ok and out:
            last = " | ".join(out.splitlines()[-3:])[:220]
        record(results, name, ok, dt, last[:140])

    if all(ok for n, ok, _, _ in results if n == "build-fakeplayer"):
        ok, dt, detail = run_4p_relay_sim()
        record(results, "sim-4p-relay", ok, dt, detail)
    else:
        record(results, "sim-4p-relay", False, 0.0, "skipped: build-fakeplayer failed")
    return results


def ini_sha256_prefix():
    h = hashlib.sha256()
    with open(ingame.INI, "rb") as f:
        h.update(f.read())
    return h.hexdigest()[:16]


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
    ap.add_argument("--tier", choices=["offline", "live"], default="offline")
    ap.add_argument("--no-deploy", action="store_true")
    ap.add_argument("--expect-ini-prefix", default=None)
    a = ap.parse_args()
    results = tier_offline() if a.tier == "offline" else tier_live(no_deploy=a.no_deploy, expect_ini_prefix=a.expect_ini_prefix)
    passed = sum(1 for _, ok, _, _ in results if ok)
    total = len(results)
    print(f"\nSCORECARD ({a.tier}): {passed}/{total} PASSED", flush=True)
    return 0 if passed == total else 1


if __name__ == "__main__":
    sys.exit(main())
