# Changelog

## [1.7.0] - 2026-12-30

- New: **sheet metal — 8 new tools, 96 total** (was 88): `create_sheet_metal` (base flange from a rectangle: length × width × thickness), `add_edge_flange` (flange on a sheet edge), `add_sketch_bend` (bend along a sketch line), `add_hem` (folded-over edge), `add_jog` (offset step in the sheet), `cut_sheet_metal` (rectangular cut through the sheet), `flatten_sheet_metal` (flatten / unflatten), `export_flat_pattern` (flat pattern to DXF).
- All 8 live-tested on SOLIDWORKS 2026 via Claude MCP (2026-12-30), measured: base sheet 100x60x2 = exactly 12,000 mm3; 20 mm 90° edge flange on the top edge = 15,742.5 mm3, flat blank 100x78.71, overall height 22 — flange length is measured from the inner face of the base sheet; 20x10 cut = exactly -400 mm3; DXF flat pattern verified at 100x78.712 including the cut; sketch bend keeps the volume at 12,000 mm3 and the blank returns to 100x60; closed hem length 10 = 13,839.7 mm3, blank 100x69.2; jog offset 10 = 12,000 mm3, folded 100x50.58x14, blank 100x60.
- `add_jog` offsets towards -Z by default; pass `reverse=true` for +Z.
- Known limitation, stated plainly: in the `export_flat_pattern` DXF, bend lines land on the same layer as the cut lines unless a Custom Map file is supplied via the optional `map_file` parameter.
- Uninstaller: warns first, listing any running interfering apps (SolidWorks, Claude, ChatGPT / Codex, Cursor, VS Code, the MCP server); on OK it force-closes only those, then uninstalls and removes the install folder. Cancel aborts and closes nothing; a silent uninstall does not force-close anything.
- Installer MCP registration (Claude / ChatGPT+Codex / Gemini / Cursor / VS Code detection) unchanged from 1.6.0. ChatGPT desktop / Codex registration still not live-tested (login blocked).

## [1.6.0] - 2026-12-29

- New: **automatic MCP registration in the installer.** Setup detects the AI apps installed on the PC — Claude Desktop, ChatGPT desktop / Codex, Gemini CLI, Cursor, VS Code, including Microsoft Store (MSIX) installs — shows only the detected ones as checkboxes (pre-ticked), and registers the SolidWorks MCP server in each ticked app. Users drive SolidWorks from their own subscription; no API key and no Python needed.
- The MCP server now ships as a standalone exe (`solidworks-mcp.exe`, PyInstaller onedir, dependency pinned to mcp 1.x in an isolated build venv), so end users need no Python install. Setup size grows to ~22 MB.
- Registration is done by a small helper (`register-mcp.exe`) as the original (non-elevated) user: it backs up each config before editing, preserves unrelated entries, leaves malformed configs untouched, and creates the config when the app is installed but has none yet.
- The add-in is enabled by default: the installer sets the per-user load-at-startup flag as the original user, so both the Active and Start Up ticks in Tools > Add-ins are on and the add-in loads every time SolidWorks opens.
- Uninstall removes the MCP registration from every supported app (only our entry, only if it still points at this install) and asks the user to close SolidWorks and the AI apps first, so no locked files or stale entries remain. Install + build + uninstall verified live on Windows 11 / SOLIDWORKS 2026 SP3.2 with Claude Desktop (Store install); ChatGPT desktop registration included, not yet live-tested.

## [1.5.4] - 2026-11-23

- `make_drawing` now follows the same overwrite discipline as `save_as`/`export_file`: the bridge refuses to replace an existing PDF/.slddrw unless `overwrite=true`, the MCP wrapper and the pane declaration carry the flag, and the chat pane's confirmation popup covers it too. (Found by an external code review.)
- The /ping version now derives from the assembly version instead of a hardcoded string (also from that review).
- Small hardening from the same review: the chat history no longer allocates a new Font per line (cached regular/bold fonts); the one-time TLS setup flags are `volatile`; model-supplied numbers are parsed with InvariantCulture; the Gemini response paths report a clean error when a provider returns a non-JSON response.

## [1.5.3] - 2026-11-23

- Overwrite confirmation popup in the chat pane: when `save_as`/`export_file` targets an existing file, the user is asked first (Yes/No, default No) - even if the model passed `overwrite=true` on its own. Declining returns an error to the model, which (with stop-on-error) ends the turn; the file is left untouched. The bridge/MCP path is unchanged (no popup; the flag rule applies).
- The add-in self-heals its load-at-startup flag on load: if the flag is absent for the current user (e.g. the elevated installer wrote it into a different admin account's hive), ConnectToSW sets it; an explicit user-set 0 is respected.
- Registration now sets SolidWorks' per-user load-at-startup flag (`HKCU\Software\SolidWorks\AddInsStartup`): Register.bat writes it after RegAsm and the installer writes it via a [Registry] entry, so the add-in no longer needs re-enabling in Tools > Add-ins after every start (live-verified 2026-11-22).

## [1.5.2] - 2026-11-21

Third static-review round (all findings verified against the source before fixing):

- The three auxiliary bridge clients now send the `X-SWAI-Bridge: 1` header (probe.py, the terminal Gemini client, examples/test_client.py) - they had been left behind when the bridge gained its header gate in 1.5.1 and were refused with 403; the terminal client also no longer misreports a refusal as "bridge unreachable" (HTTPError is handled separately from connection failures).
- Stop-on-error is now enforced by the execution loops, not just requested in the instructions: when a tool call fails, the remaining calls in the same model batch are answered as "not executed" and the turn ends with the exact error. Applies to the Gemini client and to both OpenAI-compatible modes (Chat Completions and Responses). The shared system instruction no longer permits a corrective retry - it says stop and report, matching the project rule.
- Malformed tool-argument JSON can no longer degrade into an empty-arguments execution (which could build with default dimensions, e.g. a 50x30x20 box the user never asked for): the OpenAI argument parsers return null on invalid JSON / array / scalar, and the executor refuses the call with an error. The Gemini path treats non-object args the same way.
- Shutdown no longer deadlocks against itself: BridgeServer.Stop runs on the main thread that in-flight handlers marshal back to via Control.Invoke, so the bounded wait now pumps messages (DoEvents) instead of sleeping; and MainThreadDispatcher refuses worker-thread work after disposal instead of silently running COM calls on the wrong thread (calls from the main thread itself still run directly).
- Closing/disabling the add-in mid-request is now safe: the pane marks itself gone on Dispose, stops appending to its controls, refuses further tool execution (which, with stop-on-error, ends the turn), and no longer touches disposed buttons on the way out.
- Overwrite protection reached parity: the C# SaveAs (also behind export_file) refuses to replace an existing file unless `overwrite=true` is passed - previously only the MCP Python wrappers checked. The pane tool declarations document the new parameter.
- Pane Provider box is now a preset list: Gemini (native) plus OpenAI, Anthropic (Claude), NVIDIA, OpenRouter, DeepSeek, Groq, Together, Mistral, xAI (Grok), Ollama (local) and a free-form Custom slot. Picking a preset fills its base URL and a suggested model; each preset remembers its own API key, model, base URL and API flavour (per-preset user env vars; legacy single-slot settings migrate automatically).
- Overwrite discipline for the pane model: the `save_as`/`export_file` declarations and the shared system instruction now state that `overwrite=true` is only for when the user explicitly asked to replace the file; a refused save must be reported, never silently retried with the flag.
- Docs: README status lines and this changelog were harmonized.

## [1.5.1] - 2026-11-21

- Supersedes the v1.5.0 installer: that Setup was built ~40 seconds BEFORE the final 1.5.0 DLL rebuild, so its payload carried the previous (1.4.3-stamped) DLL. Rebuild order matters - DLL first, installer second. (Found by a timestamp audit in a second static review.)
- Bridge: /command and /info now require an `X-SWAI-Bridge: 1` header. A web page cannot set a custom header without a CORS preflight (never granted), which closes the drive-by localhost-command vector; the MCP server sends the header. /ping stays open as a health check.
- Bridge: real HTTP status codes (403 forbidden, 404 unknown route, 413 body too large, 500 command failure) instead of 200 for everything; the MCP server parses error bodies accordingly. Shutdown wait for in-flight requests raised from 5 s to 15 s.
- MCP server: WRITE_ACTIONS completed with the document/file-level mutations (open, close_active, save_as, export_file) so they get the same pacing pause as the modelling writes.

## [1.5.0] - 2026-11-21

- New: **Planner** - a Plan button next to Send in the chat pane. A casual request ("build a three-step shaft for a 20 mm diameter") is first turned into a precise step-by-step plan by a stateless, tool-free model call that also reads the live document state: numbered steps with exact tools and coordinates, an explicit assumptions list for anything unspecified, the expected volume after each major step, and the stop-on-error rule. The plan is shown in the conversation and loaded into the input box - review it, edit any number, then press Send to execute. Verified live end to end: the stepped shaft was built with zero errors at 22,751.989 mm3 against a 22,776.547 mm3 analytic expectation (the delta is exactly the planned 2 mm fillet).
- Bridge hardening (from a static review): request bodies are now read as BYTES, not chars - a body with multibyte text (e.g. Persian) previously hung the request, because Content-Length counts bytes. Header (16 KB) and body (1 MB) caps and 30 s socket timeouts were added, and Stop now waits (up to 5 s) for in-flight requests to finish before the add-in tears down.
- OpenAI-compatible client: refuses to send the API key over plain HTTP to a non-loopback host (local Ollama/LM Studio over http://localhost still work).
- SelectEdges: "top"/"bottom" now fall back to the axial ends when a part's rims are not Z-axis circles - e.g. a revolved shaft lying along X, where the Z-only selector matched nothing. Verified live: a radius-5 fillet on the shaft's tip rim (17,083.41 -> 16,951.51 mm3).

## [1.4.3] - 2026-11-20

- Fix: on-face cuts (add_hole_on_face, cut_profile_on_face and family) could consume the wrong profile — FeatureCut4 was called without selecting the just-closed sketch, so with several sketches in the document it sometimes cut an older profile instead (in a watch-strap test it removed a whole strap rectangle instead of the drawn 2x2 square). The cut now selects its own sketch explicitly before cutting.
- The hole circle is drawn with AddToDB and its creation is checked, instead of failing silently into a misleading "profile does not overlap" error.
- Cut failures now append diagnostics to the error message: the sketch name and the model-space bounding box of its geometry, so a misplaced or wrong profile is visible at a glance.
- Verified live on a flat plate 132x12x3: a through Ø2 hole measured 4,742.575 mm3 and a 2x2 through square 4,730.575 mm3, both exact.

## [1.4.2] - 2026-11-20

- Fix: fillet/chamfer edge selectors "top"/"bottom" now work on round parts — circular rims lying in the top/bottom plane are matched too, and the target height is derived from the edges themselves instead of the part box (which silently mismatched and matched nothing). Verified live: chamfer with edges=top on a cylinder, first try.
- Fix: on-face tools (add_hole_on_face and family) pick the face whose box actually contains the given point when several faces share one plane (e.g. a strap top and a pocket floor at the same height), instead of whichever tied face the body lists first.

## [1.4.1] - 2026-11-20

- Custom add-in icon (the project's eye logo, transparent background): shown in the Task Pane tab (CreateTaskpaneView3 image list, 20-128 px PNGs) and in the Tools > Add-ins dialog (16x16 PNG + registry Icon Path).
- Installer: Setup.exe and uninstall entries carry the icon (app.ico); the icon files ship next to the DLL.
- Fix: the chat pane no longer prints a duplicate near-invisible "SolidWorks AI Chat" title line inside the conversation on open.

## [1.4.0] - 2026-11-20

### Batch 3 - assembly, mates, drawing, printability, mesh (88 of 88 covered)
- Assembly: insert_component / delete_component / replace_component /
  set_component_transform / list_components / get_assembly_bounding_box
  (top-level components only).
- Mates: add_mate (coincident / concentric / parallel / perpendicular /
  distance / angle) with geometric verification after creation and
  automatic revert if it does not take; suppress_mate / delete_mate.
- check_interference, check_motion, swept_region (section loops per step,
  no union outline).
- make_drawing (PDF export), check_printability (overhangs + islands only),
  slice_mesh / compare_with_mesh (STL only).
- Verified live (all 8 acceptance test groups): parts block 64,000 mm3,
  pin 15,707.963 mm3, plate 25,716.815 mm3; assembly bbox min (-20,-20,0),
  max (110,20,50); interference exactly 12,566.371 mm3, then none; motion
  steps 10 then 30, clash-free; coincident mate seats the pin at z = 40;
  concentric axis offset 0; swept_region loop 313.062 mm2 at both steps
  (pi*10^2 = 314.159 ideal - tessellation); drawing PDF; printability
  overhang 0 / islands none / bed 1,600 / height 40, and a real overhang of
  exactly 3,200 with bed 400; slice loop 1,600; mesh diffs 0.
- Fixes found by the live tests: dimension-value lists now accept JSON
  strings and numeric-key objects, not only plain arrays; the tessellation
  readers convert the VARIANT arrays the .NET interop returns (a plain
  double[] cast silently produced zero triangles); save_as creates the
  destination folder and names the real cause when the target file is
  already open as another document.

## [1.3.0] - 2026-11-20

### Batch 2D - dimensions, equations, combine/split, reorder (72 of 88 covered)
- list_dimensions / set_dimension: dimensions in the 'D1@Feature' form;
  set writes, rebuilds, verifies and restores on refusal, reporting why
  (equation-driven, reference dimension, impossible value).
- list_equations / set_equation / set_equations / delete_equation:
  global variables and dimension equations, replace-in-place by name,
  all-or-nothing with rollback, broken-equation detection.
- combine_bodies (add / subtract / common) and split_body.
- reorder_feature: move a feature before another, reference-geometry
  parents travel with it, original order restored on refusal.
- Verified live (all acceptance tests exact): dimension 8->12 mm =
  96,000 mm3; equation chain 80,000 -> 96,000 mm3; split + combine add
  120,000 mm3; combine subtract 72,000 mm3; reorder 62,391.505 mm3.
- Implementation notes: split uses the Intersect recipe (PreSplitBody /
  PostSplitBody create nothing from C# on SW2026); combine tries a
  sequence of call variants, selection marks first.

## [1.2.0] - 2026-11-20

### Batch 2C - Hole Wizard, threads, text on face (63 of 88 covered)
- add_hole_wizard: ISO clearance / counterbore / countersink / tapped
  holes; tapped in cosmetic or fully modeled form (real Thread feature).
- add_thread: metric internal/external threads cut with the Thread
  feature, with diameter validation against the actual edge.
- add_text_on_face: embossed or engraved sketch text on any planar face.
- Verified live (all six acceptance tests): clearance M6 exactly
  23,657.881 mm3, counterbore M5 23,466.597 mm3, tapped M6 cosmetic
  exactly 23,803.65 mm3, tapped modeled 23,771.921 mm3, external thread
  2,356.194 -> 2,155.246 mm3, internal thread -> 30,702.783 mm3,
  engraved "A1" 24,000 -> 23,969.11 mm3.

### Chat pane redesign (ui-ux-pro-max design system)
- Navy/blue token palette (design-system/solidworks-ai-chat/MASTER.md),
  navy title band, semantic muted/destructive colors, Send shows
  "Sending..." while a request runs.
- Labels AutoSize (no clipping at any Windows display scaling); the top
  section resizes with the provider mode; form width capped at 640px.
- Persian replies render as proper RTL paragraphs; markdown markers from
  the model are stripped from the display.
- Base URL is an editable preset combo (Ollama, NVIDIA, OpenRouter,
  Groq, DeepSeek); Show/Hide toggle next to the API key.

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

First release. (The repository was made public later, on 2026-12-23.)
Everything below was built and **verified live** on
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
