#!/usr/bin/env python3
"""
register_mcp.py - register/unregister the SolidWorks MCP server in AI apps.

Stdlib only, so it can be packed with PyInstaller into register-mcp.exe
(and also run directly as a .py during development).

Usage:
    register_mcp.py install   --exe <path-to-solidworks-mcp.exe> [--apps claude,codex,cursor,vscode,gemini] [--dry-run] [--home DIR]
    register_mcp.py uninstall --exe <path-to-solidworks-mcp.exe> [--apps ...] [--dry-run] [--home DIR]

Behaviour:
  * Without --apps, only apps whose config directory already exists are
    touched (detection). With --apps, exactly those apps are processed
    (the installer only offers tasks for detected apps, so an explicit
    selection is trusted and missing folders/files are created).
  * Only the "solidworks" entry is added/updated/removed. Everything else
    in the user's config is preserved.
  * Before any write, a timestamped backup (<file>.bak-YYYYMMDD-HHMMSS)
    is made. Writes are atomic (temp file in same folder + os.replace).
  * A malformed config is reported and skipped, never overwritten.
  * Uninstall removes our entry only if its command path matches --exe
    (or the entry has no command at all). If the user pointed the entry
    somewhere else, it is left alone.
  * Run this as the original (non-elevated) user: config paths are
    resolved from the user profile, so an elevated/admin profile would
    register into the wrong account. The installer uses
    runasoriginaluser for exactly this reason.

Exit codes: 0 = everything requested succeeded (or was already in the
desired state); 2 = partial (some app skipped/errored/kept); 1 = usage.
"""

import argparse
import glob
import json
import os
import re
import sys
import tempfile
from datetime import datetime

try:
    import tomllib  # Python 3.11+, read-only; used only to validate/extract
except Exception:  # pragma: no cover
    tomllib = None

SERVER_NAME = "solidworks"
APPS = ("claude", "codex", "cursor", "vscode", "gemini")
MARKER_BEGIN = "# --- SolidWorks AI Bridge (managed by register-mcp) ---"
MARKER_END = "# --- end SolidWorks AI Bridge ---"


# --------------------------------------------------------------------------
# Path resolution
# --------------------------------------------------------------------------

def default_home():
    # USERPROFILE on Windows, HOME elsewhere. The installer runs us as the
    # original user, so this is the real user's profile.
    return os.environ.get("USERPROFILE") or os.path.expanduser("~")


def app_targets(home):
    """Return {app: [(config_path, kind, json_key), ...]} for every app.

    kind is "json" or "toml". Claude may have two targets (normal install
    and Microsoft Store / MSIX install); both are returned when present.
    """
    roaming = os.path.join(home, "AppData", "Roaming")
    local = os.path.join(home, "AppData", "Local")

    claude = [(os.path.join(roaming, "Claude", "claude_desktop_config.json"),
               "json", "mcpServers")]
    # Microsoft Store (MSIX) install: the package folder exists from
    # install time even when the config file does not yet, so match the
    # package folder and derive the config path inside it.
    for pkg in sorted(glob.glob(os.path.join(local, "Packages", "Claude_*"))):
        if os.path.isdir(pkg):
            claude.append((os.path.join(
                pkg, "LocalCache", "Roaming", "Claude",
                "claude_desktop_config.json"), "json", "mcpServers"))

    return {
        "claude": claude,
        "codex": [(os.path.join(home, ".codex", "config.toml"), "toml", None)],
        "cursor": [(os.path.join(home, ".cursor", "mcp.json"),
                    "json", "mcpServers")],
        "vscode": [(os.path.join(roaming, "Code", "User", "mcp.json"),
                    "json", "servers")],
        "gemini": [(os.path.join(home, ".gemini", "settings.json"),
                    "json", "mcpServers")],
    }


def is_detected(app, targets, home=None):
    """An app counts as installed when its config directory exists, or
    (for the main apps) its Microsoft Store package folder exists even
    before the app first created its config."""
    for path, _kind, _key in targets:
        if os.path.isdir(os.path.dirname(path)):
            return True
    if home:
        local = os.path.join(home, "AppData", "Local", "Packages")
        patterns = {
            "claude": ("Claude_*",),
            "codex": ("OpenAI.ChatGPT_*", "ChatGPT_*",
                      "OpenAI.Codex_*", "Codex_*"),
            "gemini": (),
        }.get(app, ())
        for pattern in patterns:
            if any(os.path.isdir(p)
                   for p in glob.glob(os.path.join(local, pattern))):
                return True
        if app == "gemini" and os.path.isdir(os.path.join(
                home, "AppData", "Roaming", "Gemini")):
            return True
    return False


# --------------------------------------------------------------------------
# Small helpers
# --------------------------------------------------------------------------

def norm_path(p):
    if not p:
        return ""
    return os.path.normpath(str(p)).replace("/", "\\").casefold()


def backup_and_write(path, text):
    """Back up existing file (timestamped), then write atomically."""
    folder = os.path.dirname(path)
    os.makedirs(folder, exist_ok=True)
    if os.path.exists(path):
        stamp = datetime.now().strftime("%Y%m%d-%H%M%S")
        backup = "%s.bak-%s" % (path, stamp)
        n = 1
        while os.path.exists(backup):
            n += 1
            backup = "%s.bak-%s-%d" % (path, stamp, n)
        with open(path, "rb") as src, open(backup, "wb") as dst:
            dst.write(src.read())
    fd, tmp = tempfile.mkstemp(dir=folder, prefix=".register-mcp-",
                               suffix=".tmp")
    try:
        with os.fdopen(fd, "w", encoding="utf-8", newline="\n") as fh:
            fh.write(text)
        os.replace(tmp, path)
    except BaseException:
        try:
            os.unlink(tmp)
        except OSError:
            pass
        raise


class Result:
    def __init__(self, app, status, message):
        self.app = app
        self.status = status      # ok | skip | error
        self.message = message

    def line(self):
        return "[%s] %s: %s" % (self.status, self.app, self.message)


# --------------------------------------------------------------------------
# JSON configs (Claude Desktop, Cursor, VS Code, Gemini CLI)
# --------------------------------------------------------------------------

def desired_json_entry(app, exe):
    if app == "vscode":
        return {"type": "stdio", "command": exe}
    return {"command": exe}


def process_json(app, path, key, action, exe, dry_run):
    entry = desired_json_entry(app, exe)

    if os.path.exists(path):
        try:
            with open(path, "r", encoding="utf-8-sig") as fh:
                raw = fh.read()
        except OSError as exc:
            return Result(app, "error", "cannot read %s (%s); skipped"
                          % (path, exc))
        if raw.strip() == "":
            data = {}
        else:
            try:
                data = json.loads(raw)
            except ValueError as exc:
                return Result(app, "error",
                              "malformed JSON in %s (%s); left untouched"
                              % (path, exc))
        if not isinstance(data, dict):
            return Result(app, "error",
                          "%s is not a JSON object; left untouched" % path)
    else:
        if action == "uninstall":
            return Result(app, "ok", "no config at %s; nothing to remove"
                          % path)
        data = {}

    servers = data.get(key)
    if servers is None:
        servers = {}
    elif not isinstance(servers, dict):
        return Result(app, "error",
                      '"%s" in %s is not an object; left untouched'
                      % (key, path))

    existing = servers.get(SERVER_NAME)

    if action == "install":
        if existing == entry:
            return Result(app, "ok", "already registered in %s" % path)
        servers[SERVER_NAME] = entry
        data[key] = servers
        if dry_run:
            return Result(app, "ok", "would register in %s" % path)
        try:
            backup_and_write(path, json.dumps(data, indent=2,
                                              ensure_ascii=False) + "\n")
        except OSError as exc:
            return Result(app, "error", "cannot write %s (%s)" % (path, exc))
        return Result(app, "ok", "registered in %s" % path)

    # uninstall
    if existing is None:
        return Result(app, "ok", "no solidworks entry in %s" % path)
    cmd = existing.get("command") if isinstance(existing, dict) else None
    if cmd and norm_path(cmd) != norm_path(exe):
        return Result(app, "skip",
                      "solidworks entry in %s points to %s, not %s; kept"
                      % (path, cmd, exe))
    del servers[SERVER_NAME]
    data[key] = servers
    if dry_run:
        return Result(app, "ok", "would remove entry from %s" % path)
    try:
        backup_and_write(path, json.dumps(data, indent=2,
                                          ensure_ascii=False) + "\n")
    except OSError as exc:
        return Result(app, "error", "cannot write %s (%s)" % (path, exc))
    return Result(app, "ok", "removed entry from %s" % path)


# --------------------------------------------------------------------------
# TOML config (Codex / ChatGPT desktop): line-based section editing.
# tomllib can read but not write, so we replace/remove only our section
# block and preserve every other line byte-for-byte.
# --------------------------------------------------------------------------

SECTION_RE = re.compile(r"^\s*\[([^\]]+)\]\s*(?:#.*)?$")


def toml_escape(s):
    return s.replace("\\", "\\\\").replace('"', '\\"')


def our_block(exe):
    return [MARKER_BEGIN,
            "[mcp_servers.%s]" % SERVER_NAME,
            'command = "%s"' % toml_escape(exe),
            MARKER_END]


def split_toml_sections(lines):
    """Yield (section_name_or_None, [lines]) chunks in order."""
    chunks = []
    name = None
    buf = []
    for line in lines:
        m = SECTION_RE.match(line.rstrip("\r\n"))
        if m:
            chunks.append((name, buf))
            name = m.group(1).strip()
            buf = [line]
        else:
            buf.append(line)
    chunks.append((name, buf))
    return chunks


def is_our_section(name):
    if not name:
        return False
    parts = [p.strip().strip('"').strip("'") for p in name.split(".")]
    return len(parts) >= 2 and parts[0] == "mcp_servers" \
        and parts[1] == SERVER_NAME


def toml_existing_command(text, path):
    """Return (command_or_None, error_or_None)."""
    if tomllib is not None:
        try:
            data = tomllib.loads(text)
        except Exception as exc:
            return None, "malformed TOML in %s (%s); left untouched" \
                % (path, exc)
        entry = data.get("mcp_servers", {}).get(SERVER_NAME)
        if isinstance(entry, dict):
            return entry.get("command"), None
        return None, None
    # Fallback for old Pythons: regex inside our section.
    in_ours = False
    for line in text.splitlines():
        m = SECTION_RE.match(line)
        if m:
            in_ours = m.group(1).strip() == "mcp_servers." + SERVER_NAME
            continue
        if in_ours:
            cm = re.match(r'\s*command\s*=\s*"((?:[^"\\]|\\.)*)"', line)
            if cm:
                return cm.group(1).replace("\\\\", "\\").replace('\\"', '"'), None
    return None, None


def strip_our_toml(lines):
    """Remove our section(s) and marker lines; return remaining lines."""
    kept = []
    for name, buf in split_toml_sections(lines):
        if is_our_section(name):
            continue
        for line in buf:
            if line.strip() in (MARKER_BEGIN, MARKER_END):
                continue
            kept.append(line)
    return kept


def process_toml(app, path, action, exe, dry_run):
    if os.path.exists(path):
        try:
            with open(path, "r", encoding="utf-8-sig", newline="") as fh:
                text = fh.read()
        except OSError as exc:
            return Result(app, "error", "cannot read %s (%s); skipped"
                          % (path, exc))
    else:
        if action == "uninstall":
            return Result(app, "ok", "no config at %s; nothing to remove"
                          % path)
        text = ""

    existing_cmd, err = toml_existing_command(text, path)
    if err:
        return Result(app, "error", err)

    lines = text.splitlines(keepends=True)
    has_ours = any(is_our_section(name)
                   for name, _ in split_toml_sections(lines))

    if action == "install":
        if has_ours and existing_cmd is not None \
                and norm_path(existing_cmd) == norm_path(exe):
            return Result(app, "ok", "already registered in %s" % path)
        kept = strip_our_toml(lines)
        while kept and kept[-1].strip() == "":
            kept.pop()
        new_lines = kept + (["\n"] if kept else []) \
            + [line + "\n" for line in our_block(exe)]
        new_text = "".join(new_lines)
        if tomllib is not None:
            try:
                tomllib.loads(new_text)
            except Exception as exc:  # should not happen; be safe
                return Result(app, "error",
                              "internal: generated TOML invalid (%s); "
                              "left untouched" % exc)
        if dry_run:
            return Result(app, "ok", "would register in %s" % path)
        try:
            backup_and_write(path, new_text)
        except OSError as exc:
            return Result(app, "error", "cannot write %s (%s)" % (path, exc))
        return Result(app, "ok", "registered in %s" % path)

    # uninstall
    if not has_ours:
        return Result(app, "ok", "no solidworks entry in %s" % path)
    if existing_cmd and norm_path(existing_cmd) != norm_path(exe):
        return Result(app, "skip",
                      "solidworks entry in %s points to %s, not %s; kept"
                      % (path, existing_cmd, exe))
    kept = strip_our_toml(lines)
    new_text = "".join(kept)
    if dry_run:
        return Result(app, "ok", "would remove entry from %s" % path)
    try:
        backup_and_write(path, new_text)
    except OSError as exc:
        return Result(app, "error", "cannot write %s (%s)" % (path, exc))
    return Result(app, "ok", "removed entry from %s" % path)


# --------------------------------------------------------------------------
# Main
# --------------------------------------------------------------------------

def main(argv=None):
    parser = argparse.ArgumentParser(
        description="Register/unregister the SolidWorks MCP server "
                    "in AI desktop apps.")
    parser.add_argument("action", choices=["install", "uninstall"])
    parser.add_argument("--exe", required=True,
                        help="path to solidworks-mcp.exe")
    parser.add_argument("--apps", default=None,
                        help="comma list from: " + ",".join(APPS)
                             + " (default: auto-detect installed apps)")
    parser.add_argument("--dry-run", action="store_true",
                        help="report what would happen, write nothing")
    parser.add_argument("--home", default=None,
                        help="user profile folder (default: USERPROFILE); "
                             "mainly for testing")
    args = parser.parse_args(argv)

    home = args.home or default_home()
    targets = app_targets(home)

    if args.apps:
        selected = [a.strip().lower() for a in args.apps.split(",")
                    if a.strip()]
        unknown = [a for a in selected if a not in APPS]
        if unknown:
            parser.error("unknown app(s): %s (choose from %s)"
                         % (",".join(unknown), ",".join(APPS)))
    else:
        selected = [a for a in APPS if is_detected(a, targets[a], home)]
        if not selected:
            print("[ok] no supported AI app detected under %s; "
                  "nothing to do" % home)
            return 0

    worst = 0
    for app in selected:
        for path, kind, key in targets[app]:
            if kind == "json":
                res = process_json(app, path, key, args.action,
                                   args.exe, args.dry_run)
            else:
                res = process_toml(app, path, args.action,
                                   args.exe, args.dry_run)
            print(res.line())
            if res.status != "ok":
                worst = 2
    return worst


if __name__ == "__main__":
    sys.exit(main())
