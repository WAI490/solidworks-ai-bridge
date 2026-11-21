# Project State — SolidWorks AI Bridge

_This file is the project's memory for AI agents (sessions are stateless). Read it before working; update it when you finish. Last updated: 2026-11-21._

## Current status

- **Released: v1.5.0** (2026-11-21) — Planner (plan-with-approval), bridge hardening, API-key HTTP guard, SelectEdges axial fallback. Repo: github.com/WAI490/solidworks-ai-bridge (PRIVATE). The release's Setup was rebuilt in the correct order and replaced on 2026-11-21 (sha256 3f030438…).
- **Released: v1.5.1** (2026-11-21) — bridge header gate + real HTTP status codes + 15 s shutdown wait + MCP completion, PLUS the pane work journal (memory across sessions) and the redesigned pane UI. All verified live on the owner's machine the same day: header gate (no header -> 403, with header -> ok), the two-session memory test (plate 60x40x5, 12,000 mm3, recalled exactly after a full restart), and both provider views at narrow/wide widths. A further fix round from a third static review exists in the dev source as unreleased 1.5.2.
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

1. **v1.5.1 release** — see Current status.
1b. **Pane memory — APPLIED and running on the owner's machine 2026-11-21 15:29** (screenshot-verified: the new pane shows "Memory loaded: previous works and fixes are in my context (journal: C:\Users\sys\AppData\Roaming\SolidWorksAIBridge\memory.md)"). The pane keeps a work journal on disk: one entry per finished task (request, tool outcomes, report), injected into both clients' system instruction per request and into the planner's context, so works and fixes chain across sessions. Files: PaneMemory.cs + ChatPaneControl/clients wiring. Content check PASSED 2026-11-21 (two-session test): plate 60x40x5 built in session 1 (12,000 mm3 exact), SolidWorks fully restarted, and in the fresh session the pane answered from the journal with the exact dimensions, volume, centre of mass and mass. The 1.5.1 header gate was also live-verified the same evening (no header -> 403; with header -> ok). Unreleased (ships with the next version).
2. **Pane Provider section fix** — the owner flagged it on 2026-11-20 but has not yet said what exactly should change; he confirmed on 2026-11-21 that it is NOT the UI design (that is item 2b) and that he will specify it later. Ask him before touching it.
2b. **Pane UI redesign — LIVE on the owner's machine 2026-11-21 15:29** (screenshot-verified: Connection card, aligned fields, accent Send, quiet Clear, status line). OpenCode redesigned ChatPaneControl.cs (layout/styling only) on the owner's copy; it was diffed here against the dev logic (behavior methods byte-identical, SWAI_* strings identical, public surface preserved) and the pane-memory wiring was merged into the redesigned file, which is the canonical dev ChatPaneControl.cs. Remaining nicety: eyeball the Gemini provider view and narrow width once.
3. **Simulation/FEA tool batch** — blocked until the owner confirms Tools > Add-ins lists "SOLIDWORKS Simulation" in his install.
4. Watch-case strap sits at z 0..3 instead of centred (4.5..7.5) — owner aware, low priority.

## How to work (OpenCode and other agents)

1. Read this file and AGENTS.md before touching code.
2. Work the open items in order; do not redo verified work.
3. When you finish a task, update this file: move the item, record what changed and how it was verified — measured values, not claims.
4. If the owner's machine copy disagrees with this file, trust his disk for his copy's state and this file for intent — and say which one you used.
