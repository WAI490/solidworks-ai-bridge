# NOTICE — credits

This project has its own add-in architecture, built on techniques and a
tool surface from these open-source projects:

- **hjbaard/SolidWorks-MCP** (MIT, © Henk Jan Baard) — the tool surface
  this project is based on.
  https://github.com/hjbaard/SolidWorks-MCP
  - **Full tool port (2026-11-20):** all 88 of its tools were ported into
    this add-in, batch by batch (batch 1, 2A, 2B, 2C, 2D and 3), each batch
    verified live in SolidWorks against measured values before the next
    one started. Tool names and semantics follow the originals
    (rule-based edge/face selection, holes sketched on the +Z face,
    pattern selection marks, measured verification after each modelling
    call, the self-test concept, keeping the view still during writes).
    The API call shapes (FeatureCut4, FeatureFillet3, FeatureRevolve2,
    InsertFeatureShell, InsertMirrorFeature2, FeatureLinearPattern,
    FeatureCircularPattern, InsertRefPlane, material calls, and the rest)
    were read from its `session.py`/`constants.py` and re-implemented in
    C# for this add-in's dispatcher and centred-on-origin frame — no
    Python code was copied. Full per-batch mapping and acceptance
    records: `PORT_PLAN_FA.md`.
  - What is this project's own: the C# add-in architecture, the localhost
    bridge, the in-SolidWorks chat pane with provider presets, the
    Planner, pane memory, overwrite confirmation, the installer, and the
    Persian documentation.
- **soheil-mp/solidworks-mcp** (MIT, © Soheil and contributors) —
  running all COM work on the main (STA) thread and the OLE message
  filter pattern that retries calls while SolidWorks is busy.
  https://github.com/soheil-mp/solidworks-mcp
- **MatteoBaisini/solidworks-mcp** (MIT, © Matteo Baisini) — export and
  screenshot tool surface.
  https://github.com/MatteoBaisini/solidworks-mcp

No code was taken from AGPL-licensed (eyfel/mcp-server-solidworks) or
all-rights-reserved (pilotarbuza/solidworks-mcp) projects; only general,
publicly described ideas (e.g. overwrite protection) were implemented
independently.

MIT License summary: permission to use, copy, modify and distribute,
provided the copyright notice is included. Full texts live in each
project above.
