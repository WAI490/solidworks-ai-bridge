# SolidWorks AI Bridge

**Chat with an AI inside SolidWorks — and watch it build real parts.**

A SolidWorks add-in that lets a language model drive SolidWorks through the
local COM API: type *"build a mounting plate, 100×80×8, centre bore Ø16, four
Ø5 corner holes, R5 fillets — and report the measured volume"* and the part is
actually created, then verified against measured mass properties.
No 3DEXPERIENCE, no cloud CAD services, no licence check beyond your own
SolidWorks install — everything runs locally.

Persian overview: [README-fa.md](README-fa.md) · Step-by-step (FA):
[START_HERE_FA.md](START_HERE_FA.md)

## Install

**Most users: use the Setup exe.** You do not need to build anything.

1. Download `SolidWorksAIBridge-Setup-v1.7.0.exe` from the
   [Releases page](https://github.com/WAI490/solidworks-ai-bridge/releases)
   (v1.7.0 is the Latest release).
2. Close SolidWorks and your AI apps, then run the Setup. It detects the
   AI apps installed on your PC (Claude Desktop, ChatGPT desktop / Codex,
   Gemini CLI, Cursor, VS Code — including Microsoft Store installs) and
   offers to register the SolidWorks MCP server in each of them. No Python
   and no manual config editing needed.
3. Open SolidWorks. The add-in loads automatically (both **Active** and
   **Start Up** ticks in *Tools → Add-ins* are set by the installer).
4. Either ask your own AI app to build something (it uses your existing
   subscription — no API key), or open the *SolidWorks AI Chat* Task Pane
   tab, pick a provider, paste your API key, press **Save**, and type a
   request. Keys are stored only in user environment variables — never in
   this repo.

Building from source is the secondary path, for developers — see
[Build from source](#build-from-source) below.

## Status — v1.7.0 (Latest release, 2026-12-30)

New in 1.7.0: **sheet metal — 8 new tools, 96 total.** Create a base
flange, add edge flanges, sketch bends, hems and jogs, cut the sheet,
flatten it, and export the flat pattern as DXF. All 8 were live-tested
on SOLIDWORKS 2026 through Claude MCP on 2026-12-30 with measured
results (see the acceptance list below). Example: a 100×60×2 mm sheet
measures exactly 12,000 mm³; a 20 mm, 90° edge flange on its top edge
gives 15,742.5 mm³ folded and a 100×78.71 mm flat blank.

Also new: the uninstaller now warns first, listing any running apps
that would interfere (SolidWorks, Claude, ChatGPT / Codex, Cursor,
VS Code, the MCP server); on OK it force-closes only those, then
uninstalls and removes the install folder. Cancel aborts and closes
nothing; a silent uninstall does not force-close anything.

From 1.6.0, unchanged: **automatic MCP registration.** The installer
detects your installed AI apps and registers the SolidWorks MCP server
in them, so you can drive SolidWorks from your own Claude / ChatGPT /
Gemini subscription with no API key and no Python. Live-verified with
Claude Desktop (Microsoft Store install). ChatGPT desktop / Codex
registration is included but still not live-tested (login blocked).

The repository was made public on 2026-12-23. Developed and tested
end-to-end on **SOLIDWORKS Design Premium 2026 SP3.2** (rev 34.3.2),
Visual Studio 2026, Windows 11:

- Add-in self-test: 10 mm cube measured at exactly 1000 mm³.
- Chat pane build: cylinder r25×h40 → measured 78539.816 mm³ (= π·25²·40).
- Acceptance test: mounting plate built by the AI through this project's own
  tools → measured **61,591.505 mm³** vs 61,591.5 mm³ hand-computed.
- Same plate rebuilt by an **open-weight model** (NVIDIA Nemotron 3.5 Super
  120B via NVIDIA's API) through the pane's OpenAI-compatible mode.
- Batch 2A acceptance: L-profile extrude exactly 16,000 mm³ → on-face hole
  15,497.345 mm³ → slot 14,700.996 mm³, bounding box exactly 60×40×10.
- Batch 2B acceptance (all five): swept pipe 7,348.338 mm³, swept profile
  7,570.796 mm³, loft exactly 28,000 mm³, rib exactly 16,300 mm³, full
  round 15,445.487 mm³.
- Batch 2C acceptance (all six): Hole Wizard clearance M6 exactly
  23,657.881 mm³, counterbore M5 23,466.597 mm³, tapped M6 cosmetic exactly
  23,803.65 mm³ and modeled (real Thread feature) 23,771.921 mm³, external
  and internal M10x1.5 threads, engraved text "A1" (24,000 → 23,969.11 mm³).
- Chat pane redesigned with the ui-ux-pro-max design system (navy/blue
  tokens in `design-system/`): DPI-proof labels, RTL rendering for Persian
  replies, Base URL presets, show/hide API key.
- Batch 2D acceptance (all exact): dimension 8→12 mm = 96,000 mm³ and a
  negative value refused; equations '"L" = 50' driving the thickness to
  80,000 mm³, L=60 → 96,000 mm³, a direct set on the driven dimension
  refused with the equation named; split + combine add back to
  120,000 mm³; combine subtract exactly 72,000 mm³; feature reorder
  restoring 62,391.505 mm³.
- Sheet-metal acceptance (1.7.0, all 8 tools, live via Claude MCP):
  base sheet 100×60×2 = exactly 12,000 mm³; 20 mm 90° edge flange
  15,742.5 mm³, flat blank 100×78.71, overall height 22 (flange length
  is measured from the inner face of the base sheet); 20×10 cut exactly
  −400 mm³; DXF flat pattern verified at 100×78.712 with the cut;
  sketch bend keeps 12,000 mm³ and the blank returns to 100×60; closed
  hem, length 10: 13,839.7 mm³, blank 100×69.2; jog, offset 10:
  12,000 mm³, folded 100×50.58×14, blank 100×60.

## Three ways to drive it

| Path | What you use | Notes |
|---|---|---|
| **Chat pane inside SolidWorks** | The "SolidWorks AI Chat" Task Pane | No terminal at all. Gemini, or OpenAI-compatible provider presets (Chat Completions **and** Responses API) - OpenAI, Anthropic, NVIDIA, OpenRouter, DeepSeek, Groq, Together, Mistral, xAI, Ollama - each remembering its own key and model, plus a free-form Custom slot. |
| **MCP server** | Claude, Cursor, Gemini CLI, Codex, Cline... | Standard MCP (stdio); optional HTTP link mode (`http://localhost:8000/mcp`) and a Cloudflare-tunnel public link (see the security warning in `McpServer/LINK_MODE_FA.md`). |
| **Localhost bridge** | Any script | `POST http://localhost:8765/command` with `{"action": ..., "params": {...}}`. `McpServer/probe.py` is a ready-made CLI for it. |

## Tools (96 actions)

- **Core:** ping, get_info, new_part, new_assembly, create_box,
  create_cylinder, list_features, get_mass_properties, save_as, export_file,
  save_screenshot, open, rebuild, close_active, selftest.
- **Modelling (batch 1):** add_disc, add_cone, add_extruded_profile_on_plane,
  cut_profile_through_plane, add_revolved_profile, add_hole,
  add_counterbore_hole, add_fillet, add_chamfer, add_shell, add_mirror,
  add_linear_pattern, add_circular_pattern, add_plane, set_material,
  set_appearance, list_bodies, list_faces, list_edges, get_bounding_box,
  measure_distance, delete_feature, suppress_feature, unsuppress_feature.
- **Sketch & on-face (batch 2A):** add_sketch, read_sketch, extrude_sketch,
  cut_sketch, add_extruded_profile, cut_profile, add_extruded_spline,
  add_hole_on_face, add_boss_on_face, add_extruded_profile_on_face,
  cut_profile_on_face, cut_offset_pocket, add_extruded_slot, cut_slot,
  list_documents, activate_document.
- **Loft / sweep / rib (batch 2B):** add_lofted_solid, loft_sketches,
  add_swept_profile, add_swept_pipe, add_rib, add_full_round.
- **Hole Wizard / threads / text (batch 2C):** add_hole_wizard (ISO
  clearance, counterbore, countersink, tapped — cosmetic or modeled),
  add_thread (metric, internal/external), add_text_on_face (emboss/engrave).
- **Dimensions / equations / bodies (batch 2D):** list_dimensions,
  set_dimension (write-verify-restore, with the refusal reason),
  list_equations, set_equation, set_equations, delete_equation,
  combine_bodies (add/subtract/common), split_body, reorder_feature.
- **Assembly, mates, drawing, mesh (batch 3):** insert_component,
  delete_component, replace_component, set_component_transform,
  list_components, get_assembly_bounding_box, add_mate, suppress_mate,
  delete_mate, check_interference, check_motion, swept_region,
  make_drawing, check_printability, slice_mesh, compare_with_mesh.
- **Sheet metal (new in 1.7.0):** `create_sheet_metal` (base flange
  from a rectangle: length × width × thickness), `add_edge_flange`
  (flange on a sheet edge, length measured from the inner face of the
  base sheet), `add_sketch_bend` (bend along a sketch line),
  `add_hem` (folded-over edge, e.g. closed hem), `add_jog` (offset
  step in the sheet; goes −Z by default, `reverse=true` for +Z),
  `cut_sheet_metal` (rectangular cut through the sheet),
  `flatten_sheet_metal` (flatten / unflatten the part),
  `export_flat_pattern` (flat pattern to DXF).
- Frame convention: parts are centred on the origin in X/Y and grow towards
  +Z; holes are drilled on the +Z (top) face at global (x, y). Sizes in mm.
  Create operations report **measured** volume/centre of mass, so the model
  (and you) can verify the result instead of trusting the request.

The hjbaard tool port is complete: all 88 ported actions are implemented
and verified live (see `PORT_PLAN_FA.md` for the per-batch acceptance
records); the 8 sheet-metal tools added in 1.7.0 bring the total to 96.

## Known limitations

- Sketches drawn by the tools are **not fully defined** (no constraint
  solver pass); geometry is placed at exact coordinates instead.
- Profile corner radii: convex corners only.
- `extrude_sketch` with `up_to`: only `'next'` is supported.
- On-face tools do not support dimensioning from edges (`from_edges`).
- Assembly tools work on **top-level components only** (no sub-assemblies).
- `make_drawing` exports **PDF only**.
- Mesh tools (`slice_mesh`, `compare_with_mesh`) work on **STL only**.
- `check_printability` reports overhangs and islands only.
- `export_flat_pattern` DXF: bend lines land on the same layer as the
  cut lines unless you supply a Custom Map file via the optional
  `map_file` parameter.
- `add_jog` offsets towards −Z by default; pass `reverse=true` for +Z.
- `add_edge_flange` length is measured from the inner face of the base
  sheet, so overall height = base thickness + flange length.
- Verified only on SOLIDWORKS 2026 SP3.2 on one machine; other versions
  are untested. There is no automated test suite or CI yet — verification
  is the live acceptance tests recorded in `PORT_PLAN_FA.md` and
  `CHANGELOG.md`, plus the add-in self-test.

## Architecture

```
AI client (pane / MCP host / script)
        │  function calling · MCP · HTTP
        ▼
Chat clients (C#)  ·  McpServer/server.py (Python)
        │  HTTP on localhost:8765 (local only)
        ▼
SolidWorksAIAddin (C#) — runs inside SolidWorks
        │  SolidWorks COM API (main thread, busy-retry)
        ▼
     SolidWorks
```

## Build from source

Only needed if you want to change the code. **Prerequisites:** Windows;
SolidWorks (verified on 2026 SP3.2; the COM API surface used is stable
across recent versions); Visual Studio 2022 or 2026 with the
*.NET desktop development* workload; Python 3.10+ for the MCP server.

1. **Build** — open `SolidWorksAIAddin/SolidWorksAIAddin.csproj`, set
   *Release / x64*, build. **Close SolidWorks first** — it locks the output
   DLL. If your SolidWorks is installed in a non-default path, fix the three
   `SolidWorks.Interop.*` HintPaths in the csproj (default:
   `C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\api\redist\`).
2. **Register** — run `SolidWorksAIAddin/Register.bat` **as Administrator**,
   open SolidWorks → *Tools → Add-ins* → tick **SolidWorks AI Bridge**
   (second column = load at startup).
3. **Smoke test (no AI)** — `python examples/test_client.py` should ping the
   bridge and build a verified box.
4. **Chat pane** — open the *SolidWorks AI Chat* Task Pane tab, pick a
   provider, paste your key, press **Save**, type a request.
   Keys are stored only in user environment variables — never in this repo.
5. **MCP (optional)** — `cd McpServer && pip install -r requirements.txt`
   (keep `mcp<2`), then point your MCP host at `server.py`
   (example: `McpServer/mcp_config.example.json`).

Gemini note: pin `gemini-2.5-flash` — the Gemini 3 preview models returned
empty responses on the development connection, and free-tier quotas are
per-model per-day (switching the model in the pane switches the bucket).

## Security

- By default the bridge listens on **localhost only**; nothing is exposed
  to the network.
- No API keys in code or project files — environment variables only.
- The optional public-link mode is the exception: it exposes full control
  of your SolidWorks to anyone holding the link. Read
  `McpServer/LINK_MODE_FA.md` before using it, share the link with nobody,
  and close the tunnel as soon as you are done.

## Credits

The original 88 tool names and semantics were ported, batch by batch
with live acceptance tests, from
[hjbaard/solidworks-mcp](https://github.com/hjbaard/solidworks-mcp) (MIT)
and re-implemented in C# for this add-in architecture — no Python code was
copied. Techniques were also borrowed from soheil-mp's C# project (MIT)
and MatteoBaisini's project (MIT).
Full attribution: [NOTICE.md](NOTICE.md). Prior-art comparison:
[COMPARISON_FA.md](COMPARISON_FA.md).

## License

MIT — see [LICENSE](LICENSE).
