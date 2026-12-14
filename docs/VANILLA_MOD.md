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

## Not tested

A person using the radial and screens (look, hover, Esc), vanilla launch in a world, multiplayer, the conveyor
view on a ship with conveyors (networks, highlights), thrust balance with thrusters, the Freeze re-freeze path,
Home Grid with subgrids, UI scaling, gamepad.
