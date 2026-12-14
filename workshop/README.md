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
- version: `1.0.0`; change note: "First release: scripted vanilla version of the Build Tools plugin (core tools)."

State (2026-12-14): uploaded as Workshop item 3856152913, Private (https://steamcommunity.com/sharedfiles/filedetails/?id=3856152913), with the function thumbnail.
Later uploads update this item (workshop_publish reads FNSWorkshop.ledger.json) and keep the visibility set on Steam.
