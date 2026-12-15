# Vanilla mod: parity with the plugin, and how it was tested

Written for: FNS developers maintaining the scripted vanilla version of Build Tools (`vrage3-project/`).

## How the Harmony hooks were replaced

| Plugin hook | Mod replacement | Status |
|---|---|---|
| `BlockPlacerEntityComponent` Init/Destroy/BlockPlacerActive postfixes (find the placer and its target grid) | `BtGame.PlacerGrid` asks the local player controller for the character's placer each time; without a placer (empty hands) the grid under the crosshair is found by a raycast (`CubeGridComponent.TryGetClosestIntersectedBlock`) over the session's grids | Tested |
| `DrawBlockPlacement` postfixes (measure, asymmetry and overlay outlines) | `Ui3dDraw`: a mod job group `[After(typeof(RenderSubmissionBegin))]` draws while `UI3DSessionComponent._readyForDrawing` is true. Measured in 4.1.1.97: inside the window on every frame (1027 of 1027); the kit tick and a job before RenderSubmissionBegin never are | Tested; outlines now also show with empty hands |
| `ConvertGridToDynamicWhenNotAnchoredComponent` prefixes (keep frozen grids static) | Re-freeze watcher: once a second a frozen grid that turned dynamic is frozen again through the same rule-checked server job | Freeze and release tested; the re-freeze path is not |
| `ControlPanelViewModel.HandleControlPanelSelectionChanged`, `UseAction.InteractPrimaryStart` (naming selection) | Not ported | Plugin only |
| Block placer build prefix (placement blocker marks) | Not ported | Plugin only |

Server-side checks (Home Grid, Return, views, Freeze) are the plugin's `ServerRules` (Creative, Owner, NotOthers) run
on the in-process server thread through `InProcessReplicationSessionComponent.PostInvoke`, by reflection
(`ServerGate.cs`). A remote client is refused before anything moves. In the self-test the check refused with "the
game's permission check is unavailable" while a lookup was broken, i.e. it fails closed.

## Engine facts found while porting (SE2 4.1.1.97)

- `ICubeBlockStorage.GetAllCubeBlocks()` returns `Span<CubeBlockComponent?>` (a ref struct): reflection cannot invoke it
  (NotSupportedException). `CubeGridComponent.VisitAllBlocksWithComponent<CubeBlockComponent>(Action<T>, false)` works.
- `SessionComponents.TryGet<T>` requires a SessionComponent type; interfaces (`IGameMode`, `IPlayerIdentityProvider`,
  `IGameServer`) need `GameEntityExtensions.TryGet<T>(Session)`.
- `InProcessGameServerSessionComponent` implements `IGameServer.StopEntityMovement` explicitly: call it through the
  interface's MethodInfo.
- `CubeGridComponent.GetAllGridsInShip()` returns entities, not grid components.
- The client block placer component exists only while a block is equipped.
- Mod scripts may not use arrays of mod-defined structs (VRS1001 on `CellSpan[]`) or `RuntimeHelpers`.

## Self-test

`settings.json` `"SelfTest": true` (and `"IgnorePlugin": true` when the Pulsar plugin is loaded) runs `BtSelfTest.cs`
10 s after a world loads, against a grid whose entity debug name starts with "FNS Mod Test Ship" if one appears
within 45 s, otherwise the nearest grid. It logs `[FNS Build Tools] SELFTEST PASS|FAIL|SKIP <step>` lines and puts
the grid's planes back. Never ship it on.

Result, SE2 4.1.1.97, Pulsar launch with `-loadScripts`, fresh empty world plus a spawned 10-block dynamic ship:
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

Multiplayer, conveyor networks across subgrids, the Freeze re-freeze path, Home Grid with subgrids,
UI scaling, gamepad.

## Owner playtest checklist (mod v1.0.0)

Start SE2 with `-loadScripts` and without the Build Tools Pulsar plugin (or the mod stays idle). For a local test the
MCP can mount the project: `game_launch_test(projects=["FNS Build Tools"], load_scripts=True, launcher="vanilla")`.

1. In a creative world with your own ship, press **Ctrl+Alt+F3** with empty hands and with a block equipped: the radial opens.
2. **Symmetry**: all axes → CoG, then turn on symmetry mode in the block placer to see the planes; X/Y/Z alone; CoR inside a room; corridor; clear; Plane presets (save, apply on another grid, delete).
3. **Nudge** while facing along an axis: the plane moves half a cell / a cell, away from you for +.
4. **Measure**: Mark A on one block, Mark B on another (outlines and the A↔B line and label show with empty hands); Midpoint → symmetry; Clear width inside a corridor (orange lines for 10 s); Centerline readout follows your aim.
5. **Grid**: Grid info (and Thrust balance on a ship with thrusters), Home Grid (CoG) and Return, Home Grid (CoM) on a ship with rotors or connectors, Freeze and release, Release all.
6. **View**: each side, then Back from view.
7. **Inspect**: Section view (cut, flip, slab, move the cut), Conveyor view on a ship with conveyors (network colours, everything else ghosted), Asymmetry finder (red/yellow/magenta, faint boxes where mirrors are missing), Overlay off. Ghost opacity in Settings.
8. In survival or on another player's grid, Home Grid / Freeze refuse with the reason.
9. With FNS Studio Lighting (mod) also loaded: the Lighting sector works.
