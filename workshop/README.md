# Workshop: FNS Build Tools (vanilla mod)

Upload with FNS Dev MCP `workshop_publish` only (never Mod Hub: its uploads leave `Scripts/` out). The Mod Hub
project has no Mod Hub metadata, so pass these every time:

- project: `FNS Build Tools`
- title: `FNS Build Tools`
- summary: the text of `description.txt` (about 1.8 kB; the metadata record is about 3.3 kB of SE2's 5,000)
- tags: `["ModTagOther"]` (Mod Hub has no script tag)
- preview: `workshop/thumbnail.jpg` (1920 x 1080, A2 layout: two Command Bay stations with OPC Orange seats inside the measure tool's green A and
  blue B boxes, the tape, an orange clearance and a symmetry plane; badge "REQUIRES -LOADSCRIPTS";
  `thumbnail-recipe.json` re-renders it with `workshop_thumbnail`)
- version: the mod's version (`BuildToolsApp.Version`), with a change note; each upload is recorded in
  `vrage3-project/FNSWorkshop.ledger.json`

State (2026-12-17): v1.1.1 (mod UI kit 0.4.0: world changes without a game restart) on Workshop item 3856152913, Public (https://steamcommunity.com/sharedfiles/filedetails/?id=3856152913), with the function thumbnail.
Later uploads update this item (workshop_publish reads FNSWorkshop.ledger.json) and keep the visibility set on Steam.
