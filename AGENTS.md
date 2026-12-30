# AGENTS.md — SolidWorks AI Bridge

Instructions for any AI coding agent working on this project (OpenCode, Claude Code, Codex, Gemini CLI, ...). Read this fully before editing code.

## What this project is

Current version: **v1.7.0** (Latest GitHub release, 2026-12-30; repository made public 2026-12-23). v1.7.0 added 8 sheet-metal tools (96 total, was 88), all live-tested on SOLIDWORKS 2026 via Claude MCP on 2026-12-30, plus an uninstaller that warns and force-closes only running interfering apps. v1.6.0 added automatic MCP registration in the installer (`installer/` is in the repo; build via `installer/build-installer.bat`, which packs the MCP server exe in an isolated venv pinned to mcp<2); that registration is unchanged, and ChatGPT desktop / Codex registration is still not live-tested (login blocked).

A SolidWorks add-in (C#, .NET Framework 4.8, x64) that lets an LLM drive SolidWorks 2026 through its COM API: a localhost bridge (port 8765), a Python MCP server (`McpServer/server.py`), and an in-SolidWorks chat pane (Gemini / any OpenAI-compatible API, with provider presets, a Planner, and pane memory). All 96 modelling tools are implemented and live-verified on SOLIDWORKS 2026 SP3.2. Frame convention: parts are built on the Front Plane, centred on origin in X/Y, extruded towards +Z.

The original 88 tool names and semantics were ported in batches from hjbaard/SolidWorks-MCP (MIT) and re-implemented in C# — see `NOTICE.md` and `PORT_PLAN_FA.md`. Do not weaken that attribution. The 8 sheet-metal tools added in v1.7.0 (`create_sheet_metal`, `add_edge_flange`, `add_sketch_bend`, `add_hem`, `add_jog`, `cut_sheet_metal`, `flatten_sheet_metal`, `export_flat_pattern`) are beyond that port.

## Map

- `SolidWorksAIAddin/` — the add-in.
  - `SwAddin.cs` — add-in entry point, registration, startup-flag self-heal.
  - `Commands.cs` — core actions + dispatcher.
  - `CommandsFeatures.cs` … `CommandsFeatures7.cs` — tool batches (partial class `Commands`).
  - `BridgeServer.cs` — localhost HTTP bridge (port 8765, header gate).
  - `ChatPaneControl.cs` — chat pane UI and tool execution loop.
  - `GeminiChatClient.cs` — tool declarations + Gemini client.
  - `OpenAiChatClient.cs` — OpenAI-compatible client (Chat Completions + Responses).
  - `Planner.cs` — plan-with-approval.
  - `PaneMemory.cs` — work journal across sessions.
  - `MainThreadDispatcher.cs`, `OleMessageFilter.cs` — COM threading discipline.
  - `Properties/AssemblyInfo.cs` — version stamp (the /ping version derives from it).
  - `Register.bat` / `Unregister.bat` — dev registration.
- `McpServer/server.py` — MCP server (FastMCP, stdio; optional HTTP link mode). **`mcp` is pinned `<2`** in requirements — do not unpin.
- `GeminiClient/` — terminal Gemini client and Gemini CLI setup notes (Persian).
- `examples/` — smoke test client and example prompts.
- `PORT_PLAN_FA.md` — per-batch port history and acceptance records (Persian).
- `COMPARISON_FA.md` — prior-art comparison (Persian). `START_HERE_FA.md` — step-by-step user guide (Persian).
- `design-system/` — chat pane design tokens.

The Inno Setup installer sources are in this repository under `installer/` (since v1.6.0). Releases carry the built Setup exe.

## Build discipline (hard rules — every one was learned from a real failure)

1. **Always build `Release | x64`.** A Debug build is never seen by SolidWorks.
2. **Close SolidWorks completely before building** — it locks the DLL.
3. After editing files, **save (Ctrl+S) and use Rebuild Solution**, not Build. A plain Build can report "1 up-to-date" and silently skip compiling, leaving a stale DLL that looks like a code bug.
4. Registration: the dev build is registered by `SolidWorksAIAddin/Register.bat` (run as administrator). **Running the Setup installer re-registers the add-in to the installed copy** — after any installer test, re-run Register.bat or SolidWorks will keep loading the installed copy and ignore your rebuilds.
5. The add-in only works while SolidWorks is running (COM `GetActiveObject`).
6. Build order for a release: replace files → Rebuild (Release x64, SolidWorks closed) → Register.bat → live test → installer LAST. An installer built before the final DLL silently packs the old one.

## Coding rules

- `Commands` is a non-static partial class across `Commands*.cs`; new tools = a new case in the matching `ExecutePorted*` dispatcher + a function declaration in `GeminiChatClient.cs` (the OpenAI client converts them automatically) + a wrapper in `McpServer/server.py`.
- API keys NEVER go in code or files — environment variables only (`GEMINI_API_KEY`, `OPENAI_API_KEY`, `SWAI_*`).
- In files importing `SolidWorks.Interop.sldworks`, write `System.Environment` in full (`Environment` is ambiguous).
- Interop gotchas that have bitten before: `GetTessTriangles` returns VARIANT `object[]`, not `double[]` (use the `TessDoubles` converter); sketch points use `GetStartPoint2()/GetEndPoint2()/GetCenterPoint2()` (no `StartPoint` properties); before any FeatureCut4, **select the just-closed sketch explicitly** (see `CutJustClosed`) — an unselected sketch lets the cut consume the wrong profile.
- Console/installer text in English only.
- Version stamps move together: `Properties/AssemblyInfo.cs`, README.md, README-fa.md, CHANGELOG.md, START_HERE_FA.md, AGENTS.md, COMPARISON_FA.md, RELEASE_NOTES.md, and the owner's installer files. Check every surface before declaring a release done.

## Verification discipline

- Never claim a tool works without a live run in SolidWorks with measured evidence: volume (mm³), bounding box, centre of mass — compare against the analytically expected values.
- If a tool call fails twice with the same error, STOP: diagnose, report the exact error, do not retry in a loop and do not close/delete/rebuild the document to "recover".
- Parts built by the pane are throwaway tests unless the user asks to save them.
- Known limitations are listed in README.md; do not claim past them (sketches are not fully defined, assembly is top-level only, drawing is PDF only, mesh is STL only; sheet-metal DXF bend lines share the cut-line layer unless a Custom Map `map_file` is supplied; `add_jog` goes -Z by default, `reverse=true` for +Z; `add_edge_flange` length is measured from the inner face of the base sheet).

## Boundaries

- Do not publish, push, or change repository visibility — releases and pushes are handled by the owner, on his explicit command.
- Do not edit `NOTICE.md` attributions (the hjbaard port is MIT with attribution).
- Ask before deleting files, changing the installer, or touching the pane's provider settings.
