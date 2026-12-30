# NOTICE — credits

This project was written for its own add-in architecture, informed by
techniques from these open-source projects (concepts reimplemented,
not copied line-by-line):

- **hjbaard/SolidWorks-MCP** (MIT, © Henk Jan Baard) — measured
  verification after each modelling call (volume/mass/bounding box),
  self-test concept, keeping the view still during writes.
  https://github.com/hjbaard/SolidWorks-MCP
  - **Batch-1 tool port (2026-11-20):** 23 of its 88 tools were ported
    into this add-in (`SolidWorksAIAddin/CommandsFeatures.cs`, plus
    matching tools in the MCP server and the chat pane). Tool names and
    semantics follow the originals (rule-based edge/face selection,
    holes sketched on the +Z face, pattern selection marks); the API
    call shapes (FeatureCut4, FeatureFillet3, FeatureRevolve2,
    InsertFeatureShell, InsertMirrorFeature2, FeatureLinearPattern,
    FeatureCircularPattern, InsertRefPlane, material calls) were read
    from its `session.py`/`constants.py` and re-implemented in C# for
    this add-in's dispatcher and centred-on-origin frame — no Python
    code was copied. Full mapping: `PORT_PLAN_FA.md`.
- **soheil-mp/solidworks-mcp** (MIT, © Soheil and contributors) —
  running all COM work on the main (STA) thread, the OLE message
  filter pattern that retries calls while SolidWorks is busy, and
  sheet-metal hem API behaviour notes (fallback variants, teardrop
  angle limits).
  https://github.com/soheil-mp/solidworks-mcp
- **MatteoBaisini/solidworks-mcp** (MIT, © Matteo Baisini) — export and
  screenshot tool surface.
  https://github.com/MatteoBaisini/solidworks-mcp
- **chrisncm17/solidworks-mcp** (MIT) — sheet-metal tool surface
  (base flange, edge flange, flatten, sketched bend,
  normal cut, flat-pattern export, hem); tool ideas only,
  re-implemented in our own C# add-in code.
  https://github.com/chrisncm17/solidworks-mcp
- **ajisaacs/SolidWorksMcp** (MIT) — sheet-metal API notes
  (profile sketch requirement, flange position codes).
  https://github.com/ajisaacs/SolidWorksMcp
- **tian-yu200/dsh-solidworks** — edge-flange call shape
  proven on SOLIDWORKS 2026 (auto-generated profile sketch,
  OffsetDistance length setting); re-implemented in our code.
  https://github.com/tian-yu200/dsh-solidworks

- **CodeStack** (codestack.net) — flat-pattern DXF/DWG export call
  shape (ExportToDWG2 sheet-metal action, geometry/bend-line option
  values) from its public macro; re-implemented in our code.
  https://www.codestack.net/solidworks-api/document/sheet-metal/export-all-flat-patterns/

No code was taken from AGPL-licensed (eyfel/mcp-server-solidworks) or
all-rights-reserved (pilotarbuza/solidworks-mcp) projects; only general,
publicly described ideas (e.g. overwrite protection) were implemented
independently.

MIT License summary: permission to use, copy, modify and distribute,
provided the copyright notice is included. Full texts live in each
project above.
