# Vanilla mod: parity with the plugin, and how it was tested

Written for: FNS developers maintaining the scripted vanilla version of Build Tools (`vrage3-project/`).

## How the Harmony hooks were replaced

| Plugin hook | Mod replacement | Status |
|---|---|---|
| `BlockPlacerEntityComponent` Init/Destroy/BlockPlacerActive postfixes (find the placer and its target grid) | `BtGame.PlacerGrid` asks the local player controller for the character's placer each time; without a placer (empty hands) the grid under the crosshair is found by a raycast (`CubeGridComponent.TryGetClosestIntersectedBlock`) over the session's grids | Tested |
| `DrawBlockPlacement` postfixes (measure, asymmetry and overlay outlines) | `Ui3dDraw`: a mod job group `[After(typeof(RenderSubmissionBegin))]` draws while `UI3DSessionComponent._readyForDrawing` is true. Measured in 4.1.1.97: inside the window on every frame (1027 of 1027); the kit tick and a job before RenderSubmissionBegin never are | Tested; outlines now also show with empty hands |
| `ConvertGridToDynamicWhenNotAnchoredComponent` prefixes (keep frozen grids static) | Re-freeze watcher: once a second a frozen grid that turned dynamic is frozen again through the same rule-checked server job | Freeze and release tested; the re-freeze path is not |
| `ControlPanelViewModel.HandleControlPanelSelectionChanged` (naming from the Control Panel) | `NamingTool` reads the open terminal's view models twice a second and resolves the selected rows' secure ids on the server while the panel is open | Tested: terminal opened by script, two rows selected, renamed after closing it, names read back |
| `UseAction.InteractPrimaryStart` (keeps F from using the block while selecting) | Cannot be patched. Selection mode has its own key instead (Settings, default Insert, read only while the mode is on), plus **Select aimed block** on the radial | Tested in vanilla with key presses fed into the game's input: ignored with the mode off, adds and removes the aimed block with it on |
| Block placer `Build` prefix (placement blocker marks) | `BlockerTool` watches the left mouse button and reads the placer's own validation result (`Validation.CanPlace`); a gamepad or rebound place control is not seen | Tested in vanilla with clicks fed into the game's input: refused spots marked, 6 successful placements unmarked, clicks in the terminal ignored |

Server-side checks (Home Grid, Return, views, Freeze) are the plugin's `ServerRules` (Creative, Owner, NotOthers) run
on the in-process server thread through `InProcessReplicationSessionComponent.PostInvoke`, by reflection
(`ServerGate.cs`). A remote client is refused before anything moves. In the self-test the check refused with "the
game's permission check is unavailable" while a lookup was broken, i.e. it fails closed.

## Feature parity (v1.1.0)

Everything the plugin does is in the mod, with the differences listed. "Same maths" means the file in
`Scripts/Client/BuildTools/Shared/` is a copy of the plugin's game-free file (see "Shared files").

| Feature | Plugin | Mod | Difference |
|---|---|---|---|
| Symmetry, measure, grid info, thrust, Home, views, Freeze | yes | v1.0.0 | outlines also show with empty hands |
| Section view, with re-aim and 1 m steps | yes | v1.1.0 | no nudge hotkeys for the cut |
| Conveyor view with port problems, conveyor trace | yes | v1.1.0 | none |
| Split preview, weak points, leak finder, rooms, engineer access | yes | v1.1.0 | none |
| Construction, exhaust, turret arcs | yes | v1.1.0 | none |
| Asymmetry finder with left/right counterparts | yes | v1.1.0 | none |
| Fix asymmetry: plan, apply, undo, check mirror rules | yes | v1.1.0 | also skips planned blocks that overlap each other |
| Find blocks, repaint, snap to palette, undo | yes | v1.1.0 | presets come from the vanilla Paint Gun Color Picker mod |
| Snapshot and diff | yes | v1.1.0 | own folder; same file format |
| Grid stats, resource budget, preflight | yes | v1.1.0 | none |
| Batch naming | yes | v1.1.0 | selection key instead of F |
| Placement blocker marks | yes | v1.1.0 | left mouse button only |
| Hotkey per action | yes | no | menu-first by FNS UI standards: one chord |

## Shared files

`Shared/` holds copies of the plugin's game-free files; the plugin is the master. Mod scripts have no System.Linq, Regex
or System.Text.Json, so `Seq.cs` supplies the LINQ methods those files use, and three files differ (noted at their top):
`MirrorMath.cs` (no Regex), `SnapshotDiff.cs` (MiniJson) and `ConveyorAnalysis.cs` (a list instead of a struct array).
The plugin's unit tests for these files also pass against the copies (136 of 136, 2026-12-15).

## Engine facts found while porting (SE2 4.1.1.97)

- `ICubeBlockStorage.GetAllCubeBlocks()` returns `Span<CubeBlockComponent?>` (a ref struct): reflection cannot invoke it
  (NotSupportedException). `CubeGridComponent.VisitAllBlocksWithComponent<CubeBlockComponent>(Action<T>, false)` works.
- Methods with ref-struct parameters (`IPhysics.QueryCollider(BufferReference<T>, ...)`) cannot be invoked by reflection,
  but a generic helper with its own delegate type, closed over the engine types with `MakeGenericMethod`, can call them.
- Per-cell reads (`ICubeBlockStorage.IsPositionEmpty`, `TryGetCubeBlock`) go through delegates bound once, not `Invoke`.
- Mod scripts can name VRage.Library, VRage.Core, VRage.Core.Game and VRage.DCS types (definitions, prefabs, orientations,
  entities). Keen's Builder has no VRage.Physics or Game2 reference, although the game's own compile has VRage.Physics.
- `SessionComponents.TryGet<T>` requires a SessionComponent type; interfaces (`IGameMode`, `IPlayerIdentityProvider`,
  `IGameServer`) need `GameEntityExtensions.TryGet<T>(Session)`.
- `InProcessGameServerSessionComponent` implements `IGameServer.StopEntityMovement` explicitly: call it through the
  interface's MethodInfo.
- `CubeGridComponent.GetAllGridsInShip()` returns entities, not grid components.
- The client block placer component exists only while a block is equipped.
- Mod scripts may not use arrays of mod-defined structs (VRS1001 on `CellSpan[]`) or `RuntimeHelpers`.

## Self-test

`settings.json` `"SelfTest": true` (and `"IgnorePlugin": true` when the Pulsar plugin is loaded) runs `BtSelfTest.cs` and
`BtSelfTestSteps.cs` 10 s after a world loads, against a grid whose entity debug name starts with "FNS Mod Test Ship" if
one appears within 45 s, otherwise the nearest grid. It logs `[FNS Build Tools] SELFTEST PASS|FAIL|SKIP <step>` lines.
The steps that change blocks (fix, repaint, rename) run only on the test ship. Never ship it on.

### v1.1.1: mod UI kit 0.4.0 (2026-12-17)

Kit 0.4.0 (2026-12-17): SE2 4.1.1.97 never clears compiled mod scripts, so on kit 0.3.0 a second world with a different mod list in the same game session failed ("World could not be loaded"; log "same key ... Key: Client"). The kit now releases the mod's scripts when the game unloads it. Tested in vanilla SE2 4.1.1.97 with `-loadScripts`, four worlds in one session from world mod lists (Build Tools, Build Tools + another FNS mod, none, Build Tools): "scripts released for reloading" at each change, the kit started again on each load, the hotkey opened the radial from the new copy only, nothing answered in the world without the mod, no load errors. A launch without the live test tool reached the main menu with the mod mounted and logged only the usual mount warning (contentcache.vrb not in the project root); no world was loaded there, so the scripts were not run without the live tool. Version check (2026-12-17): the v1.1.1 build logs "mod v1.1.1 loaded" in a world with all three FNS scripted mods, its hotkey opens the menu, and the scripts are released and loaded again after a world without mods.

### v1.1.0 (2026-12-15, SE2 4.1.1.97, Pulsar launch with `-loadScripts`, fresh empty world)

**46 pass, 0 fail, 0 skip** with a 67-block ship (a deck with a battery, cargo container, two conveyor tubes and a hydrogen
thruster; a sealed room; an open room; one-block necks between them) and a battery equipped. The edits are read back from
the client's own grid: 2 blocks placed and removed, 62 blocks painted, snapped and put back, 1 block renamed.

Speed on The Barn (4,150 blocks, 4 grids, a saved world with unfinished and damaged blocks): whole preflight 234 ms, weak
points 204 ms, conveyor view 38 ms, construction 26 ms, stats 33 ms; a running overlay costs 0.05 ms per check, four times a second.

Checked by script on further test grids: turret arcs with a rocket turret; components needed by a half-built block; fix
asymmetry swapping a left window for its right counterpart, then Check mirror rules (0 mismatches) and undo; blocker
marks for occupied cells, and for armour and a turret on another grid; Control Panel naming.

Rules, on the test ship: owned by an NPC, fix asymmetry, repaint and rename were each refused ("not your grid") and nothing
changed. In survival on the player's own grid, fix asymmetry was refused ("creative mode only"); repaint and rename worked.

Bug found in v1.0.0 and fixed: the block placer sits on a tool entity below the character, so the mod never found it and
always used the crosshair's grid, even with a block equipped. The crosshair still comes first; the placer's current grid is
the fallback. The plugin's last fallback (the grid looked at earlier) is left out on purpose.

### v1.1.0 in vanilla SE2, no Pulsar (2026-12-15, .NET 9, `-loadScripts`, FNS's private se-mcp for live access)

**45 pass, 0 fail, 1 skip** (the Studio Lighting link: that mod was not mounted). The turret, left/right window, collision
blocker, Control Panel, NPC-owner and survival checks above were repeated with the same results.

Key presses and clicks fed into the game's input (`InputDeviceManager.OnBeforeProcessInput`) found a bug the direct checks
had missed: every real click was ignored by the blocker marks, because the HUD screen also reports
`AllowsInputBelowUI = false`. The check now uses `NeedsGeneralUIInput` (false on the HUD, true in menus), and the self-test
fails if clicks would be ignored.

Closed: with simulated input, Esc held for several frames closed the radial and then also opened the pause menu. With a
real keyboard it does not: Esc only closes the window or radial (owner, 2026-12-15). No change made.

### v1.1.0 windows reworked (2026-12-15, vanilla SE2 4.1.1.97, no Pulsar)

**45 pass, 0 fail, 1 skip** (Studio Lighting link, not mounted), no exceptions in the log. The windows were also driven
button by button and checked on screenshots: preflight with Show, find, repaint and undo, fix asymmetry (15 blocks placed
and removed), naming, plane presets, block list, key capture and the opacity slider.

- Inspect is split: **Inspect** looks (preflight, views, snapshot), **Edit** changes (find, repaint, palette, fix
  asymmetry). The Edit ring also holds the naming items. One view, or none, is on at a time; "View off" turns it off.
- A button whose result is in the world closes its window. A button that cannot run is disabled and says why beside it.
- `BtLegend` puts a color key for the running view on the game's HUD (name, result, colors). If a game update moves the
  HUD panel it fails once, logs it, and results show as toasts again. The self-test waits for the key to appear.
- Settings save as they change; hotkeys are set by pressing them.

Two traps found here: `Rf.Num` returned 0 for a byte, so every swatch was black (now handles all whole-number types);
and `() => Is<T>()` inside a generic local function gave every row the first row's answer in game, so capture
`typeof(T)` in a local instead.

**Owner playtest (2026-12-15): full pass.** Vanilla launch (no Pulsar, no se-mcp) with `-loadScripts`. No errors from the
mod in the game log.

Not tried: UI scaling and narrow (16:9) screens. The test screen was ultrawide.

### v1.0.0 (2026-12-14)

SE2 4.1.1.97, Pulsar launch with `-loadScripts`, fresh empty world plus a spawned 10-block dynamic ship:
**21 pass, 0 fail**: target, info (mass, CoM offset), planes to CoG, nudge, plane presets, clear, measure A/B with
outlines drawn, clear width, thrust (refused: no thrusters), section view (cut, flip, slab, move, restore), asymmetry
finder, conveyor view, freeze, release all, Home Grid (grid + player to 0,0,0), Return, Front view, Back from view,
Studio Lighting link, radial, screens. A screenshot confirmed the asymmetry outlines.

Rerun with a richer ship (cargo container, two conveyor tubes, hydrogen thruster, battery): 21 pass, 0 fail, with
thrust balance "Forward: 1 thruster, 1.90 MN, 3.69 m off CoM" and the conveyor view "4 conveyor blocks in 1 network,
1 linked to nothing" (screenshot: networked cargo in blue, the unconnected thruster pulsing orange, the rest
ghosted). The self-test always targets through `BtGame.TestTarget`, so the real targeting path was checked
separately: with the render camera pointed at the ship, `BtGame.Aim()` hit a light armour block, `RequireTarget()`
returned the ship and `MarkAimed()` marked a 2.5 m block. Vanilla launch (no Pulsar) with `-loadScripts` reaches the
main menu.

**Owner playtest (2026-12-14): full pass.** Vanilla launch (no Pulsar) with `-loadScripts`, both FNS mods mounted,
new empty Creative world: every step of the checklist below passed, including the chord, radial, screens and the
radial with a block equipped. The game log stayed clean.

## Not tested

Multiplayer, conveyor networks across subgrids, the Freeze re-freeze path, Home Grid with subgrids, UI scaling, gamepad.
New in v1.1.0: moving-part blockers (doors,
rotors), ships over 5,000 blocks, safe zones, and the Control Panel read on a ship with many blocks.

## Owner playtest checklist (mod v1.0.0)

Start SE2 with `-loadScripts` and without the Build Tools Pulsar plugin (or the mod stays idle). For a local test the
MCP can mount the project: `game_launch_test(projects=["FNS Build Tools"], load_scripts=True, launcher="vanilla")`.

1. In a creative world with your own ship, press **Ctrl+Alt+F3** with empty hands and with a block equipped: the radial opens.
2. **Symmetry**: all axes → grid center, then turn on symmetry mode in the block placer to see the planes; X/Y/Z alone; room center inside a room; corridor; clear; Plane presets (save, apply on another grid, delete).
3. **Nudge** while facing along an axis: the plane moves half a cell / a cell, away from you for +.
4. **Measure**: Mark A on one block, Mark B on another (outlines and the A↔B line and label show with empty hands); Midpoint → symmetry; Clear width inside a corridor (orange lines for 10 s); Centerline readout follows your aim.
5. **Grid**: Grid info (with Thrust on a ship with thrusters), Home: by grid center and Return, Home: by center of mass on a ship with rotors or connectors, Freeze and release, Release all.
6. **View**: each side, then Back from view.
7. **Inspect**: Section view (cut, flip, slab, move the cut), Conveyor view on a ship with conveyors (network colors, everything else ghosted), Asymmetry finder (red/yellow/magenta, faint boxes where mirrors are missing), View off. See-through blocks in Settings. The color key is on screen while a view is on, and goes away after.
8. In survival or on another player's grid, Home Grid / Freeze / Fix asymmetry refuse with the reason; Repaint and naming
   refuse on another player's grid only. Also run Home Grid and Freeze with a block equipped.
9. With FNS Studio Lighting (mod) also loaded: the Lighting sector works.

## Owner playtest checklist (additions in mod v1.1.0)

10. **Inspect window** (Inspect ring): run the preflight check, press Show on a few rows (the window closes), open it again and use Turn off.
11. **Split preview**: aim around a ship; the red pieces follow your aim. **Leak finder**: stand in a room with a hole.
12. **Trace**: mark two conveyor blocks. **Rooms**, **Engineer access**: place a block, see "out of date", press Refresh.
13. **Blocker marks** (Measure ring): equip a block, aim where it cannot go, click. Try one against another grid.
14. **Edit window** (Edit ring): **Find blocks** by type, then **Repaint matches** and **Undo repaint**.
15. **Fix asymmetry** (Edit window): set a plane, remove a block on one side, Show plan, open the window again, Place, Undo.
16. **Naming**: turn Selection mode on, aim and press Insert on three lights, name them. Then select blocks in the Terminal's
    Control Panel, close it, and open the naming window.
17. **Snapshot** (Inspect window): take one, change the ship, show the changes.
18. **Settings**: click a hotkey, press new keys, then Default. Move the slider with a view on.
