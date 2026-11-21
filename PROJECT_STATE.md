# Project State — SolidWorks AI Bridge

_This file is the project's memory for AI agents (sessions are stateless). Read it before working; update it when you finish. Last updated: 2026-11-21._

## Current status

- **Released: v1.5.0** (2026-11-21) — Planner (plan-with-approval), bridge hardening, API-key HTTP guard, SelectEdges axial fallback. Repo: github.com/WAI490/solidworks-ai-bridge (PRIVATE). The release's Setup was rebuilt in the correct order and replaced on 2026-11-21 (sha256 3f030438…).
- **Released: v1.5.1** (2026-11-21, commit 9f1e0ff) — bridge header gate, real HTTP status codes, 15 s shutdown wait, MCP header/WRITE_ACTIONS completion, PLUS the pane-memory feature and the OpenCode UI redesign (all in the same verified build). Live-verified on the owner's machine before release: header gate (no header -> 403, with header -> ok), two-session memory test (plate 60x40x5, 12,000 mm3, recalled exactly after a full restart), both provider views at narrow/wide widths. Release assets: Setup sha256 1ac09d6b…, source zip sha256 a357ad2f… (586,892 bytes).
- **In source, NOT applied yet: v1.5.2** — third static-review round, every finding verified against the source first: auxiliary Python clients send the bridge header; stop-on-error enforced in all three client loops and the shared instruction aligned (no corrective retry); malformed tool-argument JSON is refused instead of executing with empty args; shutdown wait pumps messages instead of sleeping on the UI thread and the dispatcher refuses post-dispose worker-thread work; disposed-pane guards stop in-flight sends; C# SaveAs/export overwrite guard (parity with the MCP wrappers, `overwrite=true`); docs harmonized. Plus the owner's provider spec (implemented 2026-11-21, see item 2): pane provider presets with per-preset memory, and an overwrite-discipline rule for the pane model. Next: owner applies, Rebuilds, reruns the pane checks; the eventual GitHub release (his word only) will carry 1.5.1 + memory + UI + 1.5.2 together.
- **Follow-up fixes, 2026-11-21 (found by an OpenCode review of the applied 1.5.2 files; root cause reproduced offline against the DLL):** the overwrite-parity edit had converted the save_as/export_file pane declarations from FnFull to Fn — Fn pairs properties with the `required` array by index, so two properties with one required name threw IndexOutOfRangeException while building the tool list, breaking pane tool-calling for all three clients (Gemini sends died instantly, even plain text). Declarations restored to FnFull (path required, overwrite optional). The MCP save_as/export_file wrappers accepted `overwrite` but never forwarded it; they now send it. Fixes verified equivalent between the owner's copy (OpenCode) and dev; offline checks passed (10 MCP cases; declaration shape and OpenAI conversion produce path:string + optional overwrite:boolean, only path required; all 88 declaration names unique). Owner Rebuild pending.
- The owner's local copy and this source drift apart: he applies files by hand. If something looks stale (README, version stamps), suspect his copy before suspecting the source.

## Verified facts (do not re-litigate)

- 88 tools live-verified in SolidWorks 2026 SP3.2 (Design Premium, cracked), Windows user `sys`, project at C:\solidworks-ai-bridge.
- Planner verified end to end 2026-11-21: stepped shaft built with zero errors, 22,751.989 mm³ measured vs 22,776.547 analytic (delta = the planned 2 mm fillet).
- On-face cuts select their own sketch before FeatureCut4 (verified 2026-11-20, flat-plate test exact: 4,742.575 / 4,730.575 mm³).
- SelectEdges "top"/"bottom": Z-axis rims first, axial-end fallback for revolved parts (verified 2026-11-21: r5 tip fillet on an X-axis shaft, 17,083.41 → 16,951.51 mm³).
- create_box: length along X, width along Y, height along Z, z from 0.

## Standing rules

- **Build order: replace files → Rebuild (Release x64, SolidWorks closed) → Register.bat → test → installer LAST.** The first v1.5.0 Setup was built 42 s before the final DLL and silently packed the old one — that is why the order is law.
- Version stamps live in five places and are bumped together: Properties/AssemblyInfo.cs, BridgeServer.cs (/ping), README.md, README-fa.md, installer/build-installer.bat + SolidWorksAIBridge.iss.
- API keys never go in files or code — environment variables only.
- Never publish or push: releases run through the owner and a separate flow.
- Pane executor discipline: on error, stop — do not retry in a loop, do not close/delete the document to "recover"; report the exact error.

## Open items

1. ~~**v1.5.1 release**~~ — done 2026-11-21 (see Current status).
1a. **v1.5.2 validation — PASSED 2026-11-21.** After the follow-up fixes: owner Rebuilt (Release x64) + Registered; all four spot-checks pass — ping reports 1.5.2; probe with header answers JSON; the C# save_as guard proven by probe refusal ("already exists. Call again with overwrite=true…") — note the pane's nemotron model volunteers overwrite=true on its own, so a declaration/instruction tightening ("only when the user explicitly asks to replace") is queued to ship with item 2; stop-on-error proven live (fillet r30 on a 10 mm cube FAILED, turn ended "(Stopped: …)", no mass report). Gemini is currently geo-blocked from the owner's location (Google side, unrelated). Remaining before release: owner rebuilds with the provider-preset build (item 2, implemented in source 2026-11-21) and checks preset switching, per-preset memory and the overwrite discipline; then installer last, release on his word.
1b. **Pane memory — APPLIED and running on the owner's machine 2026-11-21 15:29** (screenshot-verified: the new pane shows "Memory loaded: previous works and fixes are in my context (journal: C:\Users\sys\AppData\Roaming\SolidWorksAIBridge\memory.md)"). The pane keeps a work journal on disk: one entry per finished task (request, tool outcomes, report), injected into both clients' system instruction per request and into the planner's context, so works and fixes chain across sessions. Files: PaneMemory.cs + ChatPaneControl/clients wiring. Content check PASSED 2026-11-21 (two-session test): plate 60x40x5 built in session 1 (12,000 mm3 exact), SolidWorks fully restarted, and in the fresh session the pane answered from the journal with the exact dimensions, volume, centre of mass and mass. The 1.5.1 header gate was also live-verified the same evening (no header -> 403; with header -> ok). Unreleased (ships with the next version).
2. **Pane Provider section fix — SPECIFIED and IMPLEMENTED in source 2026-11-21.** The owner meant the provider selection itself: the pane now offers a preset list (Gemini native; OpenAI, Anthropic (Claude), NVIDIA, OpenRouter, DeepSeek, Groq, Together, Mistral, xAI (Grok), Ollama (local), Custom). Each preset fills its base URL + a suggested model and remembers its own key/model/URL/API flavour in SWAI_P_<ID>_* user env vars (SWAI_PROVIDER saved as preset:<id>; the legacy single OpenAI-compatible slot migrates by URL match, else to Custom; legacy vars still mirrored on Save for external tools). Shipped together with the overwrite-discipline tightening (declaration text + shared instruction: overwrite=true only when the user explicitly asked to replace). Owner validation pending: rebuild, switch presets, confirm each keeps its key/model.
2b. **Pane UI redesign — LIVE on the owner's machine 2026-11-21 15:29** (screenshot-verified: Connection card, aligned fields, accent Send, quiet Clear, status line). OpenCode redesigned ChatPaneControl.cs (layout/styling only) on the owner's copy; it was diffed here against the dev logic (behavior methods byte-identical, SWAI_* strings identical, public surface preserved) and the pane-memory wiring was merged into the redesigned file, which is the canonical dev ChatPaneControl.cs. Remaining nicety: eyeball the Gemini provider view and narrow width once.
3. **Simulation/FEA tool batch** — blocked until the owner confirms Tools > Add-ins lists "SOLIDWORKS Simulation" in his install.
4. Watch-case strap sits at z 0..3 instead of centred (4.5..7.5) — owner aware, low priority.

## How to work (OpenCode and other agents)

1. Read this file and AGENTS.md before touching code.
2. Work the open items in order; do not redo verified work.
3. When you finish a task, update this file: move the item, record what changed and how it was verified — measured values, not claims.
4. If the owner's machine copy disagrees with this file, trust his disk for his copy's state and this file for intent — and say which one you used.
