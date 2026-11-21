"""
Gemini -> SolidWorks chat client
---------------------------------
A small terminal chat where GOOGLE GEMINI controls SolidWorks.

Flow:  you type -> Gemini (API) --function calling--> this script
       --HTTP localhost:8765--> SolidWorks AI Bridge add-in -> SolidWorks
       result goes back to Gemini, which answers you in words.

Setup (Windows):
  1. Get a free API key: Google AI Studio (aistudio.google.com) > Get API key
  2. Set it in the terminal (do NOT put it in code or send it in chat):
       setx GEMINI_API_KEY "your-key-here"     (then open a NEW terminal)
     or for this terminal session only:
       $env:GEMINI_API_KEY = "your-key-here"   (PowerShell)
  3. pip install -r requirements.txt
  4. Start SolidWorks with the AI Bridge add-in enabled
  5. python gemini_chat.py
  Then type, for example:  یه مکعب ۵۰ در ۳۰ در ۲۰ بساز
Type /exit to quit.
"""

import json
import os
import sys
import urllib.error
import urllib.request

BRIDGE_URL = "http://localhost:8765"


def _command(action: str, params: dict | None = None) -> dict:
    body = json.dumps({"action": action, "params": params or {}}).encode("utf-8")
    req = urllib.request.Request(
        BRIDGE_URL + "/command",
        data=body,
        headers={"Content-Type": "application/json", "X-SWAI-Bridge": "1"},
        method="POST",
    )
    try:
        with urllib.request.urlopen(req, timeout=60) as r:
            return json.loads(r.read().decode("utf-8"))
    except urllib.error.HTTPError as e:
        # The bridge answered but refused (e.g. 403 without the bridge
        # header on an old build) - that is NOT "bridge unreachable".
        return {
            "ok": False,
            "error": f"Bridge refused the request: HTTP {e.code} - "
                     + e.read().decode("utf-8", "replace"),
        }
    except urllib.error.URLError:
        return {
            "ok": False,
            "error": (
                "Cannot reach the SolidWorks AI Bridge at localhost:8765. "
                "Start SolidWorks and enable the 'SolidWorks AI Bridge' add-in."
            ),
        }


# ---- Tools Gemini can call (function calling reads the names/docstrings) ----

def solidworks_ping() -> dict:
    """Check that SolidWorks and the AI Bridge add-in are reachable."""
    try:
        with urllib.request.urlopen(BRIDGE_URL + "/ping", timeout=15) as r:
            return json.loads(r.read().decode("utf-8"))
    except urllib.error.URLError:
        return {"ok": False, "error": "Bridge unreachable at localhost:8765"}


def solidworks_get_info() -> dict:
    """Get info about the active SolidWorks document (title, path, type)."""
    return _command("get_info")


def solidworks_new_part() -> dict:
    """Create a new empty Part document from the default template."""
    return _command("new_part")


def solidworks_new_assembly() -> dict:
    """Create a new empty Assembly document from the default template."""
    return _command("new_assembly")


def solidworks_create_box(length_mm: float, width_mm: float, height_mm: float) -> dict:
    """Create a rectangular box in the active part (creates a part if none is open).
    All args in millimetres: length (X), width (Y), height = extrude depth (Z)."""
    return _command("create_box", {"length": length_mm, "width": width_mm, "height": height_mm})


def solidworks_create_cylinder(radius_mm: float, height_mm: float) -> dict:
    """Create a cylinder in the active part (creates a part if none is open).
    Args in millimetres."""
    return _command("create_cylinder", {"radius": radius_mm, "height": height_mm})


def solidworks_list_features() -> dict:
    """List all features in the active document's feature tree, in order."""
    return _command("list_features")


def solidworks_save_as(path: str) -> dict:
    """Save the active document to a full path, e.g. C:\\Parts\\bracket.SLDPRT"""
    return _command("save_as", {"path": path})


def solidworks_open_file(path: str) -> dict:
    """Open an existing SolidWorks file (.SLDPRT/.SLDASM/.SLDDRW) by full path."""
    return _command("open", {"path": path})


def solidworks_rebuild() -> dict:
    """Force-rebuild the active document."""
    return _command("rebuild")


def solidworks_close_active() -> dict:
    """Close the active document WITHOUT saving. Ask the user before using this."""
    return _command("close_active")


def solidworks_export_file(path: str) -> dict:
    """Export the active document; the extension decides the format (.STEP/.STL/.IGES)."""
    return _command("export_file", {"path": path})


def solidworks_get_mass_properties() -> dict:
    """Measured volume (mm3), mass (g), centre of mass and bounding box of the active part.
    Use it to verify the model matches the requested dimensions."""
    return _command("get_mass_properties")


def solidworks_save_screenshot(path: str) -> dict:
    """Save a BMP screenshot of the active document (isometric view) to a full path."""
    return _command("save_screenshot", {"path": path})


def solidworks_selftest() -> dict:
    """Health check: builds a 10x10x10 mm cube, verifies its measured volume is
    1000 mm3 (within 1%), closes it unsaved, reports the SolidWorks version."""
    return _command("selftest")


TOOLS = [
    solidworks_ping,
    solidworks_get_info,
    solidworks_new_part,
    solidworks_new_assembly,
    solidworks_create_box,
    solidworks_create_cylinder,
    solidworks_list_features,
    solidworks_save_as,
    solidworks_open_file,
    solidworks_rebuild,
    solidworks_close_active,
    solidworks_export_file,
    solidworks_get_mass_properties,
    solidworks_save_screenshot,
    solidworks_selftest,
]

SYSTEM_INSTRUCTION = (
    "You control SolidWorks through the provided tools. "
    "All sizes are in millimetres. "
    "Reply in the same language the user writes in (Persian by default). "
    "When the user asks for a shape, call the matching tool instead of only describing it. "
    "Tool results include measured volume/mass from SolidWorks itself - compare them with "
    "your own calculation and flag any mismatch before doing more steps. "
    "If a tool returns ok=false, explain the error briefly and say what the user should check. "
    "Never close a document without asking first."
)


def main() -> None:
    api_key = os.environ.get("GEMINI_API_KEY") or os.environ.get("GOOGLE_API_KEY")
    if not api_key:
        print("GEMINI_API_KEY is not set.")
        print("Get a key from Google AI Studio (aistudio.google.com) > Get API key, then:")
        print('  PowerShell:  $env:GEMINI_API_KEY = "your-key-here"')
        print('  CMD:         set GEMINI_API_KEY=your-key-here')
        sys.exit(1)

    try:
        from google import genai
        from google.genai import types
    except ImportError:
        print("Missing package. Run:  pip install -r requirements.txt")
        sys.exit(1)

    model = os.environ.get("GEMINI_MODEL", "gemini-2.5-flash")
    client = genai.Client(api_key=api_key)

    # Passing Python functions as tools turns on automatic function calling:
    # Gemini decides which SolidWorks tool to call, this script runs it
    # against the local bridge, and the result is sent back to Gemini.
    chat = client.chats.create(
        model=model,
        config=types.GenerateContentConfig(
            system_instruction=SYSTEM_INSTRUCTION,
            tools=TOOLS,
        ),
    )

    print(f"Gemini ({model}) connected to the SolidWorks bridge.")
    print("SolidWorks must be running with the AI Bridge add-in enabled.")
    print("Type your request (e.g. create a 50x30x20 box). /exit to quit.\n")

    while True:
        try:
            user_text = input("You> ").strip()
        except (EOFError, KeyboardInterrupt):
            print()
            break
        if not user_text:
            continue
        if user_text.lower() in ("/exit", "/quit", "exit", "quit"):
            break
        try:
            response = chat.send_message(user_text)
            print("Gemini>", response.text, "\n")
        except Exception as ex:  # network / quota / region errors from the API
            print("Gemini> [API error]", ex, "\n")


if __name__ == "__main__":
    main()
