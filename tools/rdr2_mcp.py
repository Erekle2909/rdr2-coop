"""Drive a running RDR2 (with the mod) from a test tool or an assistant, through the mod's dev bridge.

The bridge is a small HTTP server inside the mod, on 127.0.0.1 only. It is off unless the game folder holds
scripts\\RDR2Coop.devbridge (made by `on`, removed by `off`; the mod checks every 2 s, no reload needed) or the
settings say [Testing] DevBridge=Yes. Requests run on the game's own script tick.

    python tools/rdr2_mcp.py on | off                  # bridge on/off (flag file)
    python tools/rdr2_mcp.py state | net | watchdog    # JSON from the game
    python tools/rdr2_mcp.py nearby [radius] [limit]
    python tools/rdr2_mcp.py cmd "tp -283 790 118"     # the file bridge's commands: status, goto, tp, heal, menu
    python tools/rdr2_mcp.py get /global index=1572873 count=4
    python tools/rdr2_mcp.py post /watchdog reset=1
    python tools/rdr2_mcp.py wait [seconds]            # until the bridge answers
    python tools/rdr2_mcp.py deploy                    # build, copy the DLL in, hot-reload, wait for the bridge
    python tools/rdr2_mcp.py shot out.png              # screenshot of the game window
    python tools/rdr2_mcp.py log [lines]               # the mod log's last lines
    python tools/rdr2_mcp.py key enter [0.08]          # a real key press into the game window (raises it for a moment)
    python tools/rdr2_mcp.py mcp                       # the same as tools for an MCP client (stdio)
"""
import json
import os
import sys
import time
import urllib.error
import urllib.parse
import urllib.request

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
GAME = os.environ.get("RDR2_GAME", r"C:\Program Files (x86)\Steam\steamapps\common\Red Dead Redemption 2")
SCRIPTS = os.path.join(GAME, "scripts")
FLAG = os.path.join(SCRIPTS, "RDR2Coop.devbridge")
MOD_LOG = os.path.join(SCRIPTS, "RDR2Coop.log")
PORT = int(os.environ.get("RDR2_DEV_PORT", "27469"))
HEADERS = {"X-RDR2Coop-Dev": "1"}


def call(method, path, params=None, body=None, timeout=15):
    url = f"http://127.0.0.1:{PORT}{path}"
    if params:
        url += "?" + urllib.parse.urlencode(params)
    data = body.encode("utf-8") if body is not None else (b"" if method == "POST" else None)
    req = urllib.request.Request(url, data=data, method=method, headers=HEADERS)
    try:
        with urllib.request.urlopen(req, timeout=timeout) as r:
            return json.loads(r.read().decode("utf-8"))
    except urllib.error.HTTPError as e:
        try:
            return json.loads(e.read().decode("utf-8"))
        except ValueError:
            return {"ok": False, "error": f"HTTP {e.code}"}
    except (urllib.error.URLError, OSError) as e:
        return {"ok": False, "error": f"bridge not reachable on 127.0.0.1:{PORT} ({e}); is the game running with the bridge on?"}


def kv(args):
    out = {}
    for a in args:
        k, _, v = a.partition("=")
        out[k] = v
    return out


def bridge_on():
    os.makedirs(SCRIPTS, exist_ok=True)
    with open(FLAG, "w", encoding="utf-8") as f:
        f.write("dev bridge on (delete this file to turn it off)\n")
    return {"ok": True, "flag": FLAG}


def bridge_off():
    if os.path.exists(FLAG):
        os.remove(FLAG)
    return {"ok": True}


def wait_ready(secs=60):
    deadline = time.time() + secs
    last = None
    while time.time() < deadline:
        last = call("GET", "/ping", timeout=3)
        if last.get("ok"):
            return last
        time.sleep(1)
    return last or {"ok": False, "error": "no answer"}


def deploy():
    sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
    import ingame  # Windows only: builds, copies the DLL in and hot-reloads
    bridge_on()
    ingame.deploy()
    return wait_ready(60)


def shot(path):
    """Screenshot of the game window. stale=true means it's the same picture as the last shot (a covered or
    unfocused DX12 window, or a desktop the game isn't on, hands back an old frame): don't trust it as evidence."""
    sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
    import hashlib
    import winshot
    img = winshot.capture(winshot.find("Red Dead Redemption 2"))
    digest = hashlib.sha1(img.tobytes()).hexdigest()
    mark = os.path.join(b_dir(), "last-shot.sha1")
    stale = os.path.exists(mark) and open(mark).read().strip() == digest
    with open(mark, "w") as f:
        f.write(digest)
    winshot.save(img, path, 0.5)
    return {"ok": True, "path": os.path.abspath(path), "stale": stale, "foreground": winshot.last_foreground, "method": winshot.last_method}


def b_dir():
    d = os.path.join(REPO, ".ingame")
    os.makedirs(d, exist_ok=True)
    return d


def log_tail(lines=80):
    if not os.path.exists(MOD_LOG):
        return {"ok": False, "error": "no mod log at " + MOD_LOG}
    with open(MOD_LOG, "rb") as f:
        f.seek(0, 2)
        size = f.tell()
        f.seek(max(0, size - 256 * 1024))
        text = f.read().decode("utf-8", "replace")
    return {"ok": True, "lines": text.splitlines()[-int(lines):]}


# ---- MCP (stdio, JSON-RPC 2.0, one message per line) ---------------------------------------------------------

TOOLS = {
    "rdr2_state": ("Player, mission, screen, HostWorld, mirror/owned counts and engine pools.", {}, lambda a: call("GET", "/state")),
    "rdr2_nearby": ("Peds, puppets, mirrors, horses and vehicles near the player.",
                    {"radius": "number", "limit": "integer"},
                    lambda a: call("GET", "/nearby", {k: a[k] for k in ("radius", "limit") if k in a})),
    "rdr2_net": ("Roster, packet counters, each partner's last state and stand-in drift, recent notices.", {}, lambda a: call("GET", "/net")),
    "rdr2_watchdog": ("Watchdog violations and the current sample. reset=true clears them.", {"reset": "boolean"},
                      lambda a: call("POST", "/watchdog", {"reset": "1"}) if a.get("reset") else call("GET", "/watchdog")),
    "rdr2_cmd": ("Run bridge commands, one per line: status, goto <mission>, tp x y z, heal, menu <row label>.", {"lines": "string"},
                 lambda a: call("POST", "/cmd", body=a.get("lines", ""))),
    "rdr2_global": ("Read script globals (ints and floats).", {"index": "integer", "count": "integer"},
                    lambda a: call("GET", "/global", {"index": a.get("index", 0), "count": a.get("count", 1)})),
    "rdr2_log": ("The mod log's last lines.", {"lines": "integer"}, lambda a: log_tail(a.get("lines", 80))),
    "rdr2_shot": ("Screenshot of the game window to a PNG file.", {"path": "string"},
                  lambda a: shot(a.get("path") or os.path.join(REPO, ".ingame", time.strftime("shot-%Y%m%d-%H%M%S.png")))),
    "rdr2_deploy": ("Build the mod, copy it into the game, hot-reload and wait for the bridge.", {}, lambda a: deploy()),
    "rdr2_key": ("Press a real key in the game window (insert, f9, f10, escape, enter, backspace, q, e, arrows).", {"key": "string", "hold": "number"},
                 lambda a: (__import__("ingame").press(a["key"], float(a.get("hold", 0.08))), {"ok": True})[1]),
    "rdr2_bridge": ("Turn the bridge on or off (flag file).", {"on": "boolean"}, lambda a: bridge_on() if a.get("on", True) else bridge_off()),
}


def mcp():
    def send(msg):
        sys.stdout.write(json.dumps(msg) + "\n")
        sys.stdout.flush()

    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        try:
            msg = json.loads(line)
        except ValueError:
            continue
        mid, method = msg.get("id"), msg.get("method")
        if method == "initialize":
            send({"jsonrpc": "2.0", "id": mid, "result": {
                "protocolVersion": msg.get("params", {}).get("protocolVersion", "2024-11-05"),
                "capabilities": {"tools": {}}, "serverInfo": {"name": "rdr2-coop-dev", "version": "1"}}})
        elif method == "tools/list":
            send({"jsonrpc": "2.0", "id": mid, "result": {"tools": [
                {"name": n, "description": d, "inputSchema": {"type": "object", "properties": {k: {"type": t} for k, t in p.items()}}}
                for n, (d, p, _) in TOOLS.items()]}})
        elif method == "tools/call":
            p = msg.get("params", {})
            tool = TOOLS.get(p.get("name"))
            try:
                out = tool[2](p.get("arguments") or {}) if tool else {"ok": False, "error": "unknown tool"}
            except BaseException as e:  # SystemExit from ingame helpers included
                out = {"ok": False, "error": f"{type(e).__name__}: {e}"}
            send({"jsonrpc": "2.0", "id": mid, "result": {"content": [{"type": "text", "text": json.dumps(out, indent=1)}],
                                                           "isError": not out.get("ok", True)}})
        elif mid is not None:
            send({"jsonrpc": "2.0", "id": mid, "result": {}} if method == "ping" else
                 {"jsonrpc": "2.0", "id": mid, "error": {"code": -32601, "message": "method not found"}})


def main(argv):
    if not argv:
        print(__doc__)
        return 2
    c, rest = argv[0], argv[1:]
    if c == "mcp":
        mcp()
        return 0
    if c == "on":
        out = bridge_on()
    elif c == "off":
        out = bridge_off()
    elif c in ("state", "net", "watchdog", "ping"):
        out = call("GET", "/" + c)
    elif c == "nearby":
        out = call("GET", "/nearby", {"radius": rest[0] if rest else 60, "limit": rest[1] if len(rest) > 1 else 60})
    elif c == "cmd":
        out = call("POST", "/cmd", body="\n".join(rest))
    elif c == "get":
        out = call("GET", rest[0], kv(rest[1:]))
    elif c == "post":
        body = None
        if "--body" in rest:
            i = rest.index("--body")
            body, rest = rest[i + 1], rest[:i] + rest[i + 2:]
        out = call("POST", rest[0], kv(rest[1:]), body)
    elif c == "wait":
        out = wait_ready(float(rest[0]) if rest else 60)
    elif c == "deploy":
        out = deploy()
    elif c == "shot":
        out = shot(rest[0] if rest else "shot.png")
    elif c == "key":
        sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
        import ingame
        ingame.press(rest[0], float(rest[1]) if len(rest) > 1 else 0.08)
        out = {"ok": True, "key": rest[0]}
    elif c == "log":
        out = log_tail(int(rest[0]) if rest else 80)
    else:
        print(__doc__)
        return 2
    print(json.dumps(out, indent=1))
    return 0 if out.get("ok", True) else 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
