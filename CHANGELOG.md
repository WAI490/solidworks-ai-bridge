# Changelog

## [1.1.0] - 2026-11-20

### Batch 2A - sketch sessions and on-face features (54 of 88 covered)
- Interactive sketch chains (lines, arcs, splines) drawn at exact
  coordinates, sketch read-back, extrude/cut by depth or up-to-next.
- Profile extrude/cut with rotation, draft and convex corner radii;
  spline profiles.
- On-face family: holes, bosses, profiles, pockets and slots on any planar
  face, picked by direction token through a 3D point.
- Multi-document support: list_documents, activate_document.
- Verified live: L-profile extrude exactly 16,000 mm3, on-face hole
  15,497.345 mm3, slot 14,700.996 mm3, bounding box exactly 60x40x10.

### Batch 2B - loft, sweep, rib, full round (60 of 88 covered)
- add_lofted_solid / loft_sketches, add_swept_pipe, add_swept_profile,
  add_rib, add_full_round.
- Tool-argument parsing hardened: nested arrays are now accepted as JSON
  strings, flat arrays, numeric-key objects or ArrayLists, because some
  models emit deeply nested arguments in those shapes.
- Verified live (all five acceptance tests): swept pipe 7,348.338 mm3,
  swept profile 7,570.796 mm3, loft exactly 28,000 mm3, rib exactly
  16,300 mm3, full round width 6 mm and 15,445.487 mm3.

## [1.0.0] - 2026-11-20

First public release. Everything below was built and **verified live** on
SOLIDWORKS Design Premium 2026 SP3.2 (revision 34.3.2).

### Add-in core
- C# (.NET Framework 4.8, x64) SolidWorks add-in with a localhost bridge
  (`localhost:8765`) and a Python MCP server (stdio + optional HTTP link mode).
- 14 core actions: ping, info, new part/assembly, box, cylinder, feature list,
  measured mass properties, save, export (STEP/STL/IGES...), screenshot,
  self-test (10 mm cube = exactly 1000 mm³), open, rebuild, close.
- Commands run on SolidWorks' main thread (`MainThreadDispatcher`) with
  COM busy-retry (`OleMessageFilter`); create operations verify their result
  against measured mass properties.

### In-SolidWorks chat pane (Phase 2)
- A "SolidWorks AI Chat" Task Pane: type inside SolidWorks, the model builds
  the part, the answer (with measured values) appears in the pane.
  No terminal involved. UI styled to match SolidWorks (PropertyManager-style
  group headers, status dot, native palette).
- Verified: cylinder r25 x h40 built from the pane, measured volume
  78539.816 mm³ (exactly pi*25^2*40).

### Batch 1 - ported modelling tools (38 of 88 covered)
- 23 tools re-implemented in C# from hjbaard/solidworks-mcp (MIT, see
  NOTICE.md): disc, cone, profile extrude/cut on datum planes, revolved
  profile, holes + counterbore, fillet, chamfer, shell, mirror, linear and
  circular patterns, datum planes, material, appearance, body/face/edge
  listing, bounding box, distance measurement, feature delete/suppress.
- Acceptance test passed exactly: mounting plate 100x80x8 with a 16 mm centre
  bore, four 5 mm corner holes and R5 fillets measured **61,591.505 mm³**
  against a hand-computed 61,591.5 mm³.

### Model providers in the pane
- Gemini (function calling; pin `gemini-2.5-flash` - the Gemini 3 preview
  models returned empty responses on the test connection).
- OpenAI-compatible, two wire protocols: Chat Completions and the Responses
  API. Works with Ollama / LM Studio locally and with OpenRouter, Groq,
  DeepSeek and NVIDIA NIM in the cloud.
- Verified end-to-end with an open-weight model: NVIDIA
  `nemotron-3.5-super-vl-120b-a12b` rebuilt the mounting plate and reported
  the measured volume as exactly 61,591.5 mm³.
- Per-provider settings persist in user environment variables; API keys are
  never stored in code or project files.

### Tools
- `McpServer/probe.py` - send one bridge action from the command line and see
  the full JSON result (including the real error message) when debugging.

### Known notes
- Some third-party relays restrict which clients may connect (one tested
  relay accepts only whitelisted coding agents such as Codex / Cline); for
  those, drive this project's MCP server from that client instead of the pane.
- Free-tier Gemini quotas are per model per day; switching the model in the
  pane is the built-in workaround.
