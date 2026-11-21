# AGENTS.md — SolidWorks AI Bridge

Instructions for any AI coding agent working on this project (OpenCode, Claude Code, Codex, Gemini CLI, ...). Read this fully before editing code.

## Session protocol (memory)

Agent sessions are stateless, so this project keeps its memory in **`PROJECT_STATE.md`** in the repo root: current version, verified facts, standing decisions and open items. At the START of every session, read it. At the END of any task that changes code or state, update it — what changed, how it was verified (measured values), and what is next. Never redo work it marks as verified without a concrete reason, and never silently contradict a decision recorded there; flag it instead.

## What this project is

A SolidWorks add-in (C#, .NET Framework 4.8, x64) that lets an LLM drive SolidWorks 2026 through its COM API: a localhost bridge (port 8765), a Python MCP server (`McpServer/server.py`), and an in-SolidWorks chat pane (Gemini / any OpenAI-compatible API). 88 modelling tools are implemented and live-verified (v1.4.3). Frame convention: parts are built on the Front Plane, centred on origin in X/Y, extruded towards +Z.

## Map

- `SolidWorksAIAddin/` — the add-in. `Commands.cs` = core + dispatcher; `CommandsFeatures*.cs` = tool batches (partial class `Commands`); `BridgeServer.cs` = HTTP bridge; `ChatPaneControl.cs` = pane UI; `GeminiChatClient.cs` = tool declarations + Gemini client; `OpenAiChatClient.cs` = OpenAI-compatible client.
- `McpServer/server.py` — MCP server (FastMCP, stdio). **`mcp` is pinned `<2`** in requirements — do not unpin.
- `installer/` — Inno Setup installer. `PORT_PLAN_FA.md` / `ROADMAP_FA.md` — history and roadmap (Persian).

## Build discipline (hard rules — every one was learned from a real failure)

1. **Always build `Release | x64`.** A Debug build is never seen by SolidWorks.
2. **Close SolidWorks completely before building** — it locks the DLL.
3. After editing files, **save (Ctrl+S) and use Rebuild Solution**, not Build. A plain Build can report "1 up-to-date" and silently skip compiling, leaving a stale DLL that looks like a code bug.
4. Registration: the dev build is registered by `SolidWorksAIAddin/Register.bat` (run as administrator). **Running the Setup installer re-registers the add-in to the Program Files copy** — after any installer test, re-run Register.bat or SolidWorks will keep loading the installed copy and ignore your rebuilds.
5. The add-in only works while SolidWorks is running (COM `GetActiveObject`).

## Coding rules

- `Commands` is a non-static partial class across `Commands*.cs`; new tools = a new case in the matching `ExecutePorted*` dispatcher + a function declaration in `GeminiChatClient.cs` (the OpenAI client converts them automatically).
- API keys NEVER go in code or files — environment variables only (`GEMINI_API_KEY`, `OPENAI_API_KEY`, `SWAI_*`).
- In files importing `SolidWorks.Interop.sldworks`, write `System.Environment` in full (`Environment` is ambiguous).
- Interop gotchas that have bitten before: `GetTessTriangles` returns VARIANT `object[]`, not `double[]` (use the `TessDoubles` converter); sketch points use `GetStartPoint2()/GetEndPoint2()/GetCenterPoint2()` (no `StartPoint` properties); before any FeatureCut4, **select the just-closed sketch explicitly** (see `CutJustClosed`) — an unselected sketch lets the cut consume the wrong profile.
- Console/installer text in English only.

## Verification discipline

- Never claim a tool works without a live run in SolidWorks with measured evidence: volume (mm³), bounding box, centre of mass — compare against the analytically expected values.
- If a tool call fails twice with the same error, STOP: diagnose, report the exact error, do not retry in a loop and do not close/delete/rebuild the document to "recover".
- Parts built by the pane are throwaway tests unless the user asks to save them.

## Boundaries

- Do not publish, push, or change repository visibility — releases are handled by the owner through a separate flow.
- Do not edit `NOTICE.md` attributions (the hjbaard port is MIT with attribution).
- Ask before deleting files, changing the installer, or touching the pane's provider settings.
