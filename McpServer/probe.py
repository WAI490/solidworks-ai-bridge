"""
probe.py - send ONE action straight to the local SolidWorks bridge and
print the full JSON result (including the real error message, which the
chat pane's tool trace only summarises). For debugging tool failures.

Usage:
    python probe.py add_hole diameter=16 x=0 y=0
    python probe.py add_fillet radius=5 edges=z
    python probe.py list_edges
    python probe.py add_extruded_profile_on_plane depth=8 points=[[0,0],[40,0],[40,20],[0,20]]

Values are auto-typed: numbers become numbers, true/false become booleans,
[..] / {..} become JSON, everything else stays a string.
"""

import json
import sys
import urllib.error
import urllib.request

BRIDGE_URL = "http://localhost:8765/command"


def convert(raw: str):
    low = raw.lower()
    if low == "true":
        return True
    if low == "false":
        return False
    if raw.startswith("[") or raw.startswith("{"):
        return json.loads(raw)
    try:
        return int(raw)
    except ValueError:
        pass
    try:
        return float(raw)
    except ValueError:
        pass
    return raw


def main() -> None:
    if len(sys.argv) < 2:
        print(__doc__)
        return
    action = sys.argv[1]
    params = {}
    for pair in sys.argv[2:]:
        key, _, value = pair.partition("=")
        params[key] = convert(value)
    body = json.dumps({"action": action, "params": params}).encode("utf-8")
    req = urllib.request.Request(
        BRIDGE_URL, data=body,
        headers={"Content-Type": "application/json", "X-SWAI-Bridge": "1"}, method="POST")
    try:
        with urllib.request.urlopen(req, timeout=60) as r:
            result = json.loads(r.read().decode("utf-8"))
    except urllib.error.HTTPError as e:
        print(f"Bridge refused the request: HTTP {e.code} - {e.read().decode('utf-8', 'replace')}")
        return
    print(json.dumps(result, indent=2, ensure_ascii=False))


if __name__ == "__main__":
    main()
