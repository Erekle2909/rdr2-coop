"""Host side of a real story mission, with no one at the keyboard: mission dialogue and objectives as the host's game
reads them, and what a partner (the bot) receives.

    python tools/mission_host.py list                 # log the missions this save offers (no travel)
    python tools/mission_host.py run <script> [secs]  # travel to that mission's start, bot joins, watch for secs

Needs what tools/ingame.py needs (the game in Story Mode, the mod hosting locally). The game's settings file is edited
for the run ([Testing] GoToMission) and put back byte for byte afterwards. Artifacts: .ingame/<time>-mission-<script>/.
"""
import hashlib
import os
import re
import shutil
import sys
import tempfile
import threading
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import ingame  # noqa: E402
import winshot  # noqa: E402
from ingame import INI, MOD_LOG, LogTail, log  # noqa: E402

INI_SHA_PREFIX = "40cb7bc49761d1e3"


def sha(path):
    return hashlib.sha256(open(path, "rb").read()).hexdigest()


def with_testing(values, section="Testing"):
    """The settings file with [<section>] key=value lines set (added or replaced); returns the original bytes."""
    original = open(INI, "rb").read()
    text = original.decode("utf-8-sig")
    lines = text.splitlines()
    start = next((i for i, l in enumerate(lines) if l.strip().lower() == f"[{section.lower()}]"), None)
    if start is None:
        lines += ["", f"[{section}]"]
        start = len(lines) - 1
    end = next((i for i in range(start + 1, len(lines)) if lines[i].strip().startswith("[")), len(lines))
    for key, value in values.items():
        at = next((i for i in range(start + 1, end) if re.match(r"\s*" + re.escape(key) + r"\s*=", lines[i], re.I)), None)
        if at is None:
            lines.insert(end, f"{key}={value}")
            end += 1
        else:
            lines[at] = f"{key}={value}"
    bom = original.startswith(b"\xef\xbb\xbf")
    with open(INI, "wb") as f:
        f.write((b"\xef\xbb\xbf" if bom else b"") + "\r\n".join(lines).encode("utf-8") + b"\r\n")
    return original


def restore(original):
    with open(INI, "wb") as f:
        f.write(original)
    ok = sha(INI).startswith(INI_SHA_PREFIX)
    log("settings file restored" + ("" if ok else " BUT ITS HASH DIFFERS"))
    if not ok:
        raise SystemExit("settings file hash differs after restore")


def cmd_list():
    original = with_testing({"GoToMission": "list"})
    try:
        tail = LogTail(MOD_LOG)
        ingame.deploy()
        line = tail.wait_for(r"go to mission: ", 30)
        print(line or "no mission list in the log")
    finally:
        restore(original)


def shots(out_dir, every, stop):
    hwnd = winshot.find(ingame.TITLE)
    i = 0
    while not stop.is_set():
        try:
            winshot.save(winshot.capture(hwnd), os.path.join(out_dir, f"shot-{i:03d}.png"), 0.5)
        except SystemExit as e:
            log(f"screenshot failed: {e}")
        i += 1
        stop.wait(every)


def cmd_run(script, secs):
    d = ingame.run_dir("mission-" + script)
    ingame.build_bot()
    original = with_testing({"GoToMission": script})
    tail = LogTail(MOD_LOG)
    stop = threading.Event()
    bot_out = os.path.join(d, "bot.txt")
    try:
        ingame.deploy()
        line = tail.wait_for(r"go to mission: (travelling|.* is not offered)", 30)
        log(line or "no travel line")
        restore(original)   # read at load only: the game needn't keep the test setting
        original = None
        if not line or "not offered" in line:
            return 1
        bot = threading.Thread(target=ingame.bot, args=("walk", secs + 30, bot_out), daemon=True)
        bot.start()
        t = threading.Thread(target=shots, args=(d, 4.0, stop), daemon=True)
        t.start()
        deadline = time.time() + secs
        while time.time() < deadline:
            for l in tail.new():
                with open(os.path.join(d, "mod.log"), "a", encoding="utf-8") as f:
                    f.write(l + "\n")
                if re.search(r"story mission|story cutscene|dialogue:|objectives:|mission stage|error|exception", l, re.I):
                    log(l.split(" ", 2)[2] if l.count(" ") >= 2 else l)
            time.sleep(1)
    finally:
        stop.set()
        if original is not None:
            restore(original)
    for l in tail.new():
        with open(os.path.join(d, "mod.log"), "a", encoding="utf-8") as f:
            f.write(l + "\n")
    log(f"artifacts in {os.path.relpath(d, ingame.REPO)}")
    return 0


def main():
    if not sha(INI).startswith(INI_SHA_PREFIX):
        raise SystemExit("the settings file isn't the known one; not touching it")
    if len(sys.argv) >= 2 and sys.argv[1] == "list":
        return cmd_list()
    if len(sys.argv) >= 3 and sys.argv[1] == "run":
        return cmd_run(sys.argv[2], int(sys.argv[3]) if len(sys.argv) > 3 else 240)
    print(__doc__)
    return 2


if __name__ == "__main__":
    sys.exit(main())
