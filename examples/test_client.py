"""
Quick test WITHOUT any AI: talks directly to the add-in bridge.
Run SolidWorks with the add-in enabled first, then:
    python test_client.py
It pings the bridge, creates a 50x30x20 mm box and lists the features.
"""
import json
import urllib.request

BASE = "http://localhost:8765"


HEADERS = {"Content-Type": "application/json", "X-SWAI-Bridge": "1"}


def get(path):
    req = urllib.request.Request(BASE + path, headers=HEADERS)
    with urllib.request.urlopen(req, timeout=15) as r:
        return json.loads(r.read().decode())


def cmd(action, params=None):
    body = json.dumps({"action": action, "params": params or {}}).encode()
    req = urllib.request.Request(BASE + "/command", data=body, headers=HEADERS)
    with urllib.request.urlopen(req, timeout=60) as r:
        return json.loads(r.read().decode())


if __name__ == "__main__":
    print("ping:", get("/ping"))
    print("info:", get("/info"))
    print("box:", cmd("create_box", {"length": 50, "width": 30, "height": 20}))
    print("features:", cmd("list_features"))
    print("selftest:", cmd("selftest"))
