# GRIDWORX Build Tools — design brainstorm

Working notes, not a commitment. Each "SDK evidence" item comes from the
local VRAGE3 index (`scripts/query-vrage3.ps1` in dev-environment). That is
discovery evidence only. Confirm each one against the installed SE2 build
before relying on it.

## Decisions (2026-11-14)

- **CoG** = the center of the grid's block bounding box. **CoM** is offered as
  a separate pivot option.
- **Square** = align exactly to the world axes: grid forward = world forward,
  with an identity rotation. The "nearest 90°" mode is dropped.
- Grids attached by **rotors, pistons and connectors move with** the targeted
  grid as one rigid group.
- All backlog ideas are planned, not optional.

## Terms

| Term | Meaning |
| --- | --- |
| **CoG** (Center of Grid) | Center of the grid's occupied block bounding box, in grid cells. Geometric, not mass-based. |
| **CoM** (Center of Mass) | Physics center of mass. Offered separately because it matters for thrust balance, not symmetry. |
| **CoR** (Center of Room) | Center of the enclosed empty volume containing the player's cell. |
| **Span** | Inclusive block count between two cells on one axis: `abs(b - a) + 1`. |

An **odd** span has a center *cell*. An **even** span has a center *boundary*
between two cells. Every centering feature has to handle both cases, and the
UI should say which one applies ("center: block 7" vs "center: between 6 | 7").

## 1. Home Grid (origin and square)

Aim at a grid, press the hotkey:

1. Compute the target transform: CoG at world `0,0,0`, grid axes aligned to
   world axes.
2. Compute the delta `D = target * inverse(current)`.
3. Apply `D` to the grid **and** to the player character (and to any connected
   mechanical subgrids, later), so the player keeps the same relative pose.
   Zero the linear and angular velocity.
4. Store the previous transform so **Return** can undo it.

Options:

- *Orientation*: always identity. Grid forward = world forward.
- *Pivot*: CoG (default), CoM, or the aimed block.
- *Group*: rotor, piston and connector subgrids move with the same delta.
  `CubeGridComponent.GetAllGridsInShip()` is the candidate for gathering them.
- *Clearance check*: refuse, or offset along +Y, if another entity's bounds
  overlap the destination.

SDK evidence: `EntityAdmin.TeleportEntity(SkipOnReplicationFail<Entity>, WorldTransform)`
in `Game2.Simulation` ("Teleports the entity to a provided location").
`Teleported` / `MotionStateFlags.Teleported` mark discontinuous moves for
replication. These are admin tools, so expect v1 to need single-player,
creative or host-admin.

Risks: subgrids (rotors, pistons, connectors) must move with the same delta or
they tear off. Static grids may refuse transforms. Planet gravity makes the
origin a bad place on planets, so this is aimed at the Design Range or empty
space.

### Home Grid implementation notes (v0.2.0, SE2 4.0.0.3169)

- `EntityAdmin.TeleportEntity` carries `[Server("ValidateAdminAccess")]`. A
  client call becomes a server-run, admin-checked request. It calls
  `EntityTransformFunctions.Teleport`, which sets the transform plus the
  `Teleported` flag and does not clear velocity, so v0.2 refuses moving grids.
- Group = `CubeGridComponent.GetAllGridsInShip()`, which is the **Terminal**
  connection group (`a5bd777b-…`). In vanilla content its users are connectors,
  hinges, pistons and rotors. **Physical** (`262d50d2-…`) is broader; blueprint
  pasting uses it.
- Conventions come from the IL. A world point is
  `Position + rotate(local, Orientation)`, and
  `GetRelativeTransform(child, parent)` gives
  `(TransformInv(child.Pos, parent), conj(parent.Ori)·child.Ori)`. Vanilla fast
  travel uses `RelativeTransform * WorldTransform`, which takes the parent on the
  **right**. `WorldTransform * WorldTransform` takes the parent on the **left**
  (`Ori = a·b`, `Pos = a.Pos + rotate(b.Pos, a.Ori)`). `GetRelativeTransform`
  returns a `WorldTransform`, so Home Grid composes `anchor * relative`, with
  `new_anchor = (−pivot_local, identity)`. Before sending, a self-check
  confirms `old_main * rel ≈ old` (position and orientation), and aborts if not.
  v0.2.0 had the operands swapped. The self-check caught it in-game and
  nothing moved.
- Vanilla fast travel teleports the whole group inside one `Scene.MoveToDCS`
  phase. Home Grid instead sends one request per entity in the same frame, in
  order: main grid, then the other grids, then the character. Whether the
  server applies them all before a physics step is the main in-game test.
- **No C# `async`.** Game2.Client defines its own `AsyncVoidMethodBuilder`
  (compiler warning CS1685), and `NetworkStory.Task` is
  `Keen.VRage.Library.Threading.Task`. Results are polled on the UI thread
  with `IsCompleted` and `GetAwaiter().GetExceptionResult()`.
- CoM = `RigidBodyMassProperties.CenterOfMass`, assumed to be grid-local. This
  is verified in-game.

## 2. Symmetry to CoG

One action sets all three planes, or one axis via a modifier, to the CoG.

SDK evidence: `BuildingInfoComponent.AddSymmetryPlane(SymmetryPlaneAxis, int)`
and `RemoveSymmetryPlaneByAxis(SymmetryPlaneAxis)` in
`Game2.Simulation.WorldObjects.CubeGrids`. The object builder notes that
`int32.MaxValue` = a disabled plane. The planes are grid data, so they are
probably saved and replicated with the grid.

**Resolved from metadata and IL (SE2 4.0.0.3169):**

- A grid cell is 0.25 m (`CubeGridCoords.GridToLocal` = `cell · 0.25`). Grid
  boxes are max-inclusive.
- The plane `distance` is in **doubled-cell** units. `ReflectPoint` maps
  `p → 2·distance − p`. So half-cell planes are representable, and both
  odd and even spans center exactly.
- The vanilla setup places a box-centered plane at
  `2·Min + GetPlaneOffsetFromBlock(size, 0)` = `2·Min + size − 1` = `Min + Max`.
  **CoG distance per axis = `Min + Max`** of the union of block AABBs.
- `BuildingInfoComponent.AddSymmetryPlane` is a signal with
  replication-forwarding generated code. Vanilla
  `BlockPlacementSymmetrySetup.PlaceCurrentAxis` calls it through
  `PlacementTarget.AddSymmetryPlane`, and v0.1 calls the same method on
  `GridPlacementTarget`.

Still to verify in-game: calling it from a UI button behaves like vanilla's
build-input flow, in both single-player and multiplayer.

## 3. Symmetry to CoR (expansion)

1. Convert the player's position to a grid cell.
2. Flood-fill (6-connected) the empty cells from there. Occupied cells are
   walls.
3. Stop if the fill reaches the grid's bounding box (the room is not enclosed)
   or exceeds a cell budget, e.g. 50,000 cells. Report "room not enclosed".
4. Take the CoR as the center of the filled region's bounding box. Optionally
   offer the volume centroid for L-shaped rooms.
5. Set the planes, or only the axes the user picks. *Corridor mode* sets only
   the two axes across the corridor.

Decisions: in v1, any occupied cell (doors, windows, catwalks) counts as a
wall. Later options: treat open doors as walls, and ignore decorative
non-full blocks. Airtightness and pressurization did not appear in the SDK
index, so this does not depend on them.

## 4. Measure tools

- **Tape (A→B):** mark block A, then block B. Show Δx/Δy/Δz as both spans and
  meters, plus the straight-line distance. Draw a line overlay.
- **Midpoint:** the center of A→B, with odd/even handling. Optionally "set
  symmetry plane here".
- **Clear width:** aim at a face and ray-march along its normal to the next
  occupied cell. Shows interior width, for hallways and hangar doors.
- **Offset from centerline:** the HUD readout for the aimed block, e.g. "3
  blocks port of X plane, 2 up from CoG".

Overlay rendering: `UI3DDefaultRendering.DrawSymmetryPlane` and
`UI3DConfiguration` suggest that a UI3D drawing path exists for lines and
planes. Investigate reusing it.

## 5. Other ideas (backlog)

- **Asymmetry finder:** highlight blocks that have no mirrored counterpart
  across the active planes. This is a strong use case for ship builders.
- **Grid info panel:** size in blocks and meters, block count, mass, and the
  CoM-vs-CoG offset.
- **Plane nudge:** move the active plane ±1 cell or ±½ cell with a hotkey.
  Save and restore plane presets per grid.
- **Axis camera views:** snap the spectator to front, side or top views around
  the CoG. Pairs with Design Range and Studio Lighting for reference shots.
- **Thrust balance:** compare the summed thrust vectors per direction against
  the CoM.

## Phasing

| Version | Scope |
| --- | --- |
| v0.1 | Symmetry to CoG (all axes or one), grid info readout, single-player. **Verified in-game (single-player).** |
| v0.1.1 | Hotkeys with a click-through confirmation message; configurable in `settings.json`. **Verified in-game (single-player).** |
| v0.2.1 | Home Grid (CoG/CoM) + Return, moving the Terminal group and the player. **Verified in-game (single-player):** CoG, CoM, rotor/piston/hinge subgrids, connector-docked ship, Return. |
| v0.2.2 | Stop-then-home for moving grids/player (`IGameServer.StopEntityMovement`, in-process server only) and an origin clearance check (`GridIdSessionComponent` registry, world AABB overlap + 0.5 m). **Verified in-game (single-player).** |
| v0.5.0 | Tape (A/B marks), Midpoint → symmetry, Clear width at the player, centerline offset readout. Drawing: a Harmony postfix on `BlockPlacerEntityComponent.DrawBlockPlacement` (the vanilla per-frame UI3D job) using `UI3DDefaultRendering.DrawSelectionOutline`/`DrawLine` (world space) and `UI3DSessionComponent.AddText` (a `default` timeout means this frame only; `IMeshConsumer.TextAlignmentEnum`). Thicknesses are taken from vanilla defs (outline 3 / behind 0.75, dash 0.2). **Verified in-game (single-player).** |
| v0.4.0 | Symmetry to CoR with Corridor mode: `RoomFill` (6-connected BFS over `ICubeBlockStorage.IsPositionEmpty`, bitset over the grid AABB grown by one, the shell means open, 4M-cell budget), start at the character's torso cell. **Verified in-game (single-player).** |
| v0.6.0 | Live asymmetry finder: each block's box mirrored per active plane (`[d − max, d − min]`, doubled units) must match a block's exact AABB with the same `Definition` and `Color`. Rescans on `ICubeBlockStorage.Version`, plane change, or every 3 s. Orientation is not checked. **Built; in-game test pending.** |
| v0.7.0 | Grid info (`RigidBodyMassProperties.Mass/CenterOfMass` vs CoG), nudge of the camera-facing plane (`CameraSystem.RenderCameraEntity` forward → grid-local dominant axis, ±½/1 cell), plane presets in settings.json, axis views (character teleported to `gridWorld * (pivot + side·d, CreateFromForwardUp(−side, up))`, d frames the bounding sphere at 70°), thrust balance (`ThrusterComponent.Definition.ThrustPower`, direction = `BlockOrientation.TransformDirection(ThrustDirection)`, per-direction lever arm ⟂ axis). **Built; in-game test pending.** |
| v0.8.0 | **Smart Naming merged in** (selection, templates, rename preview; same code, namespace `Farvane.BuildTools`, `Diag` prefix changed). Smart Naming v0.3.0 is deprecated and creates no hooks. Naming hooks are independent of the symmetry hooks, with their own Harmony IDs. Unit tests for `NamingEngine`/`Templates` ported to xunit (60 pass). **Compiles against SE2 4.0.0.3169 (0 warnings). In-game: F selection verified (2026-11-18); rename of F and Control Panel selections verified (2026-11-19, see the server-rename row below); deprecation check dropped (the old plugin is retired).** Next: the handheld tool and radial menu, see [HANDHELD.md](HANDHELD.md). |
| v0.9.0 | **Radial menu** (`Ctrl+Alt+F3`): seven sectors and inner rings, mouse-direction wedges (highlight under the pointer, click to pick, hub goes back or closes), each action closes the menu first. Optional **Studio lighting on/off** item, found by type name when FNS Studio Lighting is installed (`StudioLightingLink`). Layout math is unit tested (`RadialGeometry`, 70 tests pass). **Radial menu and Studio lighting toggle verified in-game (single-player, 2026-11-18).** Hold-to-open and Escape are not built. See [HANDHELD.md](HANDHELD.md). |
| v0.9.1 | **Server-side rename** (`ServerRename`): the client may not set `FunctionalBlockComponent.DisplayName` (a sync property), and the Control Panel's own rename only works while the panel is open. F-selected client replicas are paired to server entities through the in-process `ReplayContext`; Control Panel rows are resolved through the server's secure-id table on each selection change, while the panel is still open. The write is posted to the in-process server with `PostInvoke`. Single-player and host only. **Verified in-game 2026-11-19:** 13 F-selected lights and 2 Control Panel lights renamed. |
| v0.10.0 | **Freeze grid** (`FreezeController`, `Ctrl+Alt+F10`, Tools screen, radial Grid sector). See "Freeze grid" below. **No game-build pin:** `SymmetryController` logs the running build against `ValidatedBuild` (4.0.0.3169) instead of refusing, and every private-field lookup goes through `Reflect.FieldRef`, so a renamed field turns off only its feature. A throwing static initializer would stop the plugin loading. **Linux:** manifest `Platforms` is `Windows;Proton;Linux` (Pulsar reports `Proton` under Steam Play), and `build.ps1` builds paths portably and runs under pwsh. Package renamed from `-win-x64` because it is managed only. 72 unit tests pass. **Built; in-game test pending.** |
| v0.11.0 | **Conveyor view** (`ConveyorViewController`, `Ctrl+Alt+Insert`, Tools screen with ghost-opacity slider, radial Check sector); rules in `ConveyorAnalysis` (15 unit tests, 87 pass). Radial **Lighting** sector with Studio Lighting presets. See "Section view and conveyor view" below. **Verified in-game (single-player, Quick Start Survival, 2026-12-04):** ghosts (block models + armour sectors), live opacity 10/25/60 %, network highlights visible through walls, restore on toggle off. Open ends limited to two-port tubes after the test (46 → 20 on the damaged Aquila, 0-4 on intact grids). Port outlines: owner playtest pending. Known: subgrids (wheels, piston/rotor tops) stay solid. |
| v0.12.0 | **Inspect window** (`Ctrl+Alt+Shift+F3`, radial Inspect sector). Shared `OverlayEngine`/`OverlayController` (one overlay at a time; per-block and per-sector looks normal/ghost/hidden, highlights, outlines; recompute on block-storage or group changes; item-by-item restore). Conveyor view moved onto it and extended to subgrids, docked grids and subparts (`ConveyorGroupConnections` merge networks across grids). **Section view** (`SectionCut`; whole blocks, armour per 8 m sector, nudge keys move the cut). **Split preview** (lockstep searches, `SplitAnalysis.Detached`) and **weak points** (articulation points, ≤ 25k blocks); contacts from collider cell occupancy with `IsMountPointAvailable` (falls back to face contact). **Leak finder** (`RoomFill.FindLeak`; gap = tightest-ringed path cell). **Conveyor trace** (`ConveyorAnalysis.Links/Route`). **Find blocks** (type, name, colour, off-palette vs a Paint Color Picker preset). **Fix asymmetry** (plan/apply/undo/check; vanilla rotation via `BlockSymmetriesDefinition.GetRotationToMirror` + `ReflectRotationFromSign`; Left/Right and LH/RH counterparts oriented P·O·S, chirality axis from mirrored `OccupiedGridCellsGroups`; pivot from `ComputeBlockBoundsAndRotation` maths; placement in one in-process server job). **Grid stats** (PCU, mass, components from `CubeBlockDefinition`). 136 unit tests. **Verified in game (single-player, Quick Start Survival + FNS Armour Shapes Probe, 2026-12-04)** through script seams: conveyor view (same numbers as v0.11; subgrids: 4 grids on the FTUE mine), section cut (103 models hidden, 6/6 sectors hidden/ghosted) and slab, weak points (8 on the Aquila, mount check active), split preview (predicted 18 blocks in 2 pieces; removing the block in game split off exactly 18 blocks as 2 grids), leak path and gap, trace (route and "not connected"), find (type, colour, off-palette vs a Paint Color Picker preset), stats, fix asymmetry on a fixture (plan 3 incl. 2 left/right swaps; apply placed FNSHalfSlopedPanel2x1RightHeavy250 and WindowCurvedwithSideRight250 exactly on plan; plan then "nothing to fix"; undo removed exactly those), check mirror rules (pivot maths matches every block; AREV-E6 386 pairs: 0 real mismatches, 70 turned-but-same-footprint). Fixed during the test: block names from definitions (prefab/blueprint blocks are "Root Entity"), definitions incl. subclasses, trimmed names, inventory check without an engine assertion, aimed block via any cell. No overlay over 50 ms. Owner playtest pending for the visuals (outlines, highlights, Inspect window, hotkeys). |
| v0.13.0 | **Radial icons** (stroked SVG paths on the top ring) and **toggle dots** (`RadialItem.IsOn`, failures show no dot). **Preflight** (`OverlayController.Evaluate` computes an overlay without applying it; `OverlayFrame.Issues`). **Construction view** (`BuildProgress`, `EffectiveIntegrity`; missing items from `CubeBlockDefinition.GetItemsForProgress(buffer, EffectiveBuildProgress, 1)` as the grinder does). **Exhaust check** (client `ThrusterEffectsComponentDefinition.FlameLength` in metres; flame leaves opposite `ThrustDirection`, to verify in game; SE2 4.0 has no flame damage). **Turret arcs** (server-side `AutoTargetingDefinition`: no azimuth limits, Min/MaxElevation, MaxEngagementRange; rays marched through own cells; Fibonacci-sphere blind spots 50 m out). **Rooms** and **engineer access** (`OpenGrid` bitmap sampled once, ≤ 32M cells; doors open for access; reach = hand tools' `MaxInteractionDistance`); heavy overlays set `RecomputeOnChange = false` and show out-of-date instead. **Resource budget** in stats (`BlockParts` scans `Entity.Components` on the client and the in-process server twin; generators `MaxItemsPerSecondConsumed × ConversionRate`, solar `MaxOutput` as peak, storage `MaxDischargeRate`, thrusters `ResourcesRequiredToThrust` in the powerable's `ConsumedResource.Type`, blocks `ConsumedResource.Amount`). **Snapshot diff** (JSON per grid name in the settings folder; diff by cell box). **Repaint** (server job sets `CubeBlockComponent.Color` as the paint tool does; HSV via Avalonia `Color.ToHSV`; undo keeps old HSV; self-check after replication). 159 unit tests. **Verified in game (single-player, Quick Start Survival, 2026-12-05)** through script seams: resource budget (Aquila: hydrogen only, storage 2,000 L/s vs 10 thrusters 40 L/s; hydrogen thrusters' ConsumedResource is Hydrogen; vanilla seats, LCDs and doors use 0 kW; test rig: reactor 20,000 kW + battery 1,600 vs ion 240 + turret 50), construction (half-built battery: 6 steel plate, 4 electronics), exhaust (rig ion flame hits the block behind it; all 10 Aquila flames clear of the hull, which confirms the flame leaves opposite ThrustDirection), turret arcs (83% clear, 65.7% coverage), rooms (Aquila: 3 rooms, 65.8 m³ cabin), engineer access (82/82 through doors; tool reach 1.5 m from the welder), leak (cabin sealed), preflight (rows and Show), snapshot diff (1 repainted), repaint, snap to palette with self-check, undo repaint; radial icons, toggle dots and the Lighting ring's A/B item seen in screenshots; Inspect window layout. Fixed: preflight counts isolated conveyor blocks and treats no turrets as a pass. Owner playtest pending. |
| v0.14.0 | **Placement blocker marks** (`PlacementBlockerController`, toggle `Ctrl+Alt+Shift+\`, radial Check ring, Tools screen; saved as `MarkPlacementBlockers`). See "Placement blocker marks" below. 166 unit tests. **Verified in game (single-player, Quick Start Survival, 2026-12-06)** by forcing the placer's preview, running the game's `ValidatePlacement` twice and sending the placer's own `Build(true, Start)`: cells (12 blocks around the Aquila's hydrogen tank, each with its shared cells), another grid (AREV-E6: 15 blocks by collider hit plus 47 armour and detailing blocks by position), a piston across grids (4 blocks by cells on the piston-top grid and `Piston150` on the parent grid by collision), nothing in the way (marks cleared, reasons listed), toggle off (marks cleared), the saved toggle loaded on the next start, outlines and names in a screenshot. Not exercised: a moving part of the same grid, a click from the mouse. |
| v1.0.0 | **First PluginHub release.** No new features: v0.14.0 with the validated-build note moved to SE2 4.1.1.84 (all patch targets and compiled game references resolve; every patch group applies in game). |
| v1.0.1 | **Server tools follow the game's rules** (PluginHub review of v1.0.0). `ServerRules.Check` runs inside each in-process server job before anything changes and mirrors the vanilla handler for the same action: fix asymmetry apply/undo need `IGameMode.IsCreative`, owner (`PermissionsSessionComponent.IsOwner` on the root entity, as `ValidateEntityOwnership`) and `IGameplayRules.CanPlaceBlocks`/`CanRemoveBlocks` per cell box; repaint and its undo need owner and `CanCustomize` per grid (as `PaintShip`); rename needs owner; freeze (static and brake fallback) needs creative and owner. Player = server `IPlayerIdentityProvider.LocalIdentity`. Fails closed; all or nothing; refusal reason in the tool's message (rename: toast). Validated on SE2 4.1.1.90 (all patch targets and compiled references resolve). **Verified in game (single-player, fresh world, 2026-12-09)** by posting each job through the real in-process route on a bench grid owned by the player: creative: paint, rename, place, remove, freeze/unfreeze and the brake gate all pass; survival (`CreativeGlobal` off): paint and rename pass, place, remove, freeze and the gate refuse "creative mode only"; grid moved to the NPC identity: all six refuse "not your grid" and nothing changes. Jobs ran on the In-Process Server Thread. Held server entities can outlive their block: after removal, `TryGet`, the hierarchy walk and `DebugName` throw (`DebugName` on the server thread crashed the game), so repaint and rename skip blocks for which `ServerRules.Exists` (`Entity.TryGetFromDataEntity(entity.Data)` returns the same instance) is false, and log names go through `ServerRules.NameOf`. Verified the same day: a repaint or rename that holds a block removed in between skips it and still changes the others. Not exercised: a safe zone, the toast and message text in the UI. |
| v1.0.2 | **Home Grid, Return and the views follow the game's rules** (PluginHub re-review of v1.0.1). They move things with `EntityAdmin.TeleportEntity`, whose `[Server("ValidateAdminAccess")]` check accepts every client in 4.1.1.90 (`CoreValidators.HasAdminAccess` returns true), and Home also called `IGameServer.StopEntityMovement` on the group. Now `HomeController.Gate` posts `ServerRules.GateJob` (shared with the freeze brake gate; per target `(Entity, Need)`, reports the failing index) and stops or moves nothing until it passes: Home and Return need creative, the main grid owned (`Need.Owner`) and every attached or docked grid not owned by another identity (`Need.NotOthers`, the closest `OwnershipComponent` as `PermissionsSessionComponent.GetOwner` reads it, so unowned subgrids still move); the views and Back from view need creative. As a client of a remote server `ClientReplication` throws, so these refuse there. Sweep of every client-to-server call in the plugin: in-process jobs (place, remove, paint, rename, freeze, gate) all run `ServerRules.Check`; `StopEntityMovement` only after a gate; symmetry planes go through `BuildingInfoComponent` signals with `[Server("ValidateEntityOwnership")]`. **Verified in game (4.1.1.90, 2026-12-10)** through the real HomeController entry points with the placer aimed at a bench grid: creative and own grid: Home, Return, a view and Back from view all work; survival: Home and views refuse "creative mode only" and nothing moves; NPC-owned grid: Home refuses "not your grid ('Grid')" and nothing moves, views still work (creative only). The 20-case job matrix and the removed-block cases pass again. Not exercised: a mechanical or docked subgrid, a remote server. **Home clearance check fixed:** it read the private `GridIdSessionComponent._gridIds` registry, which 4.1.x no longer puts on the client session, so it logged "grid registry unavailable" and skipped the check (every earlier version, when run on 4.1.x). It now lists grids with `Session.GetEntitiesOfType<CubeGridComponent>()`, as the snapshot tool does, and refuses if that fails. |
| later | Features to be discussed; MP/admin validation |

v0.1 comes first because it is the lowest-risk proof that the grid symmetry
API can be driven from a client plugin. Home Grid moves entities, which is the
riskiest part.

## Freeze grid (v0.10.0)

Purpose: while building in space, a bump from the player, a ship or a stray block shouldn't send the grid
drifting off.

**Engine facts (IL, SE2 4.0.0.3169):**
- `GridPhysicsComponent.SetGridMotion(bool)`: `true` sets `GridMotionType = Motion.Static` (0) and clears
  `RigidBodyData`, which zeroes the velocity. `false` sets Dynamic (2). `GridMotionType` is a replicated sync
  property (`__InternalMotionTypeProperty.SyncPropertySet`), so it is set on the server. The only vanilla
  caller is the anchoring test. There is no "convert to station" request, and `IGameServer` only has
  `StopEntityMovement`.
- `ConvertGridToDynamicWhenNotAnchoredComponent.RunAnchoringTest` sets a static grid dynamic when
  `TryFindAnyAnchoringPoint` finds no voxel. It runs from `OnAddedToScene` (world load),
  `OnBlocksChanged` (a removed block whose AABB, inflated by 2 m, contains `_anchoringPosition`, which stays
  at grid-local 0,0,0 when no anchor was ever found), and the anchoring voxel's change and removal handlers.
  It is gated by `IsAnchoringTestNeeded` (static && `StaticGridsOverridesComponent.GridsNeedSupport`, which
  defaults to true and has no setter callers) and skipped above `MaxBlocksToTest` (100000).
- Thrust is disabled for grids connected to a static grid (`ThrustComponent…CheckIfConnectedToStaticEntity`).

**Implementation:**
- The client replica of the looked-at grid is paired to its server entity through the in-process
  `ReplayContext`, and a job is posted with `PostInvoke`. These are the same helpers as the server rename,
  now `internal` in `ServerRename`. On the server the job calls `SetGridMotion(true)` and records the server
  `GridPhysicsComponent` in a `ConditionalWeakTable`, which is weak and thread-safe because the hooks run on
  the server thread.
- Harmony prefixes skip `OnBlocksChanged`, `OnAnchoringVoxelChanged`, `OnAnchoringVoxelEntityRemoved` and
  `RunAnchoringTest` for recorded grids. `IsAnchoringTestNeeded` returns false for them too. The entry
  points are patched as well as the getter because the getter is small enough for the JIT to inline, and
  the entry points are reached through delegates.
- Grids that are already static are refused, and only grids recorded here can be unfrozen. A station or a
  voxel-anchored grid is never made dynamic.
- Session only: nothing is written. A saved frozen grid is re-tested on load and, if floating, loads dynamic
  at rest. This is still to be confirmed in-game.
- Types are found by simple name (the namespace is `…CubeGrids.Physicss`) and members by name. Pulsar compiles
  the source on the player's machine, so no compile-time reference to these internals is made. If any are
  missing, Freeze uses a **brake** instead: `IGameServer.StopEntityMovement` every 100 ms from a
  `DispatcherTimer`.

## Placement blocker marks (v0.14.0)

Purpose: when the game refuses a placement, show which blocks are in the way. A block's cells come from its
colliders, so the block that takes a cell is often not the one that looks like it does.

**Engine facts (SE2 4.0.0.3169):**
- A place click is `BlockPlacerEntityComponent.Build(bool value, ControlActivation activation)`, the handler of
  the `PlaceBlock` input. It refuses when `Validation.CanPlace != Success` (a `BuildResultEnum` flag set), or for
  a free-floating preview without new-grid mode, and then raises `OnPrefabCannotPlace` (press only). It returns
  earlier, without placing, in delete mode and during symmetry setup.
- `OnPrefabCannotPlace` is a few instructions long and is called from the async state machine of `Build`, so
  the JIT may inline it past a Harmony patch. The prefix goes on `Build` instead (reached through the input
  delegate) and repeats its conditions.
- `BlockPlacementValidation` fills `CanPlace` every frame. `FailedOccupiedGridCells`: each box of
  `ActivePrefab.OccupiedGridCellsGroups`, moved by `Transforms.Rotation` with
  `Translation = Transforms.GetMountedPosition()` (`BoundingBoxI.TransformMaxInclusive`), must be empty in the
  target grid's block storage, its projections and its blocks being added. `FailedOccupiedCollision`:
  `BlockPlacementTester.CanBlockBePlaced` queries `MainCollider` at `Transforms.SnappedTransform` within
  `BlockPlacerConfiguration.BuildCollisionCheckSeparatingDistance` (0.01 m) and `CollisionCheckLayers`. Hits on
  the target grid count only for a block subpart (`IBlockPhysicsColliderProvider.IsSubpart`); hits on any other
  grid count. The same flag is set when the camera is inside the preview. A second query uses
  `SubgridCollider` (a rotor head, a piston top) with no target grid.
- The collision check ignores the target grid only when `Validation.NewGrid` is false, and it reads the value
  of the frame before. One forced validation therefore reports a collision with the target grid's own blocks;
  the second one is right.
- A collider hit maps to its block through `GridPhysicsComponent.TryGetEntityFromSubCollider(hit.SubCollider)`.
  Armour has no entry there (its collider is the grid's armour mesh), and `NearestQueryHit.Position` lies on
  shared faces, so it cannot name the armour block either.
- The mirrored copies of symmetry mode are not validated on the client; the server skips the ones that do not
  fit and the game reports "some blocks not built".

**Implementation:**
- Prefix on `Build` (press with `Start` only). It reads the placer's state at once (the preview moves on the
  next frame): `Validation`, a copy of `Transforms`, `ActivePrefab`, `AlignedGrid.Target`. Exceptions are caught
  and logged; after three the check stays off until the toggle is used again.
- Cells: `PlacementBlockers.Find` walks the transformed cell groups with `TryGetCubeBlock` (up to 2M cells) and
  keeps, per block, the bounds of the cells it shares with the placement.
- Collision: `PlacementCollision` repeats both collider queries and maps hits to blocks. For another grid whose
  armour was hit, armour blocks (no `BlockRenderComponent`) with a cell centre inside the collider's bounding
  box are added. It lives in its own class behind `NoInlining`, so a game update that moves one of its types
  fails that call only and cell blockers keep working.
- The result is posted to the UI thread (block names come from `BlockCatalog`) and published as an immutable
  snapshot. A postfix on `DrawBlockPlacement` draws it: block box red, shared cells yellow, names, and the
  other reasons as text at the spot for 8 s. A mark is skipped once its block is destroyed.
- Each refused click replaces the snapshot; no blockers means an empty one. Toggling off sets it to null.

## Section view and conveyor view (planned)

Owner decisions (2026-12-04): the section cut hides **whole blocks**; the conveyor
view shows every other block as a **ghost**; ghost opacity is a **live slider**.

### Render spike (SE2 4.0.0.3169, 2026-12-04, se-mcp on FNS Lookdev Bench)

| Question | Result |
| --- | --- |
| Ghost a functional block | `BlockRenderComponent._renderer.FullRenderModel.SetOpacity(f)`: works, dithered see-through |
| Change opacity again later | Yes, any time (0.25 → 0.6 → 1 tested): the slider just re-sends the value |
| Hide a functional block | `SetRenderFlagsState(Visible, false)`; `true` restores |
| Armour | Not per block: one `ArmorRenderComponent` per grid, meshed in 32-cell (8 m) `ArmorRenderSector`s. Opacity and Visible work per sector |

All of it is client-only rendering: nothing replicates, nothing is saved, collision is unchanged.

### Conveyor view

- Ghost layer: every armour sector, plus every functional block that is not a conveyor
  or conveyor-connected, at the slider's opacity (default 25 %). Armour can ghost as a
  whole because all armour is "not conveyor". Conveyors and blocks with a
  `ConveyorComponent` stay solid.
- Network colours: one colour per `ConveyorSubgraph` through `IHighlightable.AddHighlight`
  on `BlockRenderComponent` (to verify). Orphans: a conveyor block outside the largest network.
- Port checks from the model's `Conveyor*` dummies: connected (green), facing a block with
  no matching port (red, near miss), open end (grey).
- **Ghost opacity slider** (0-100 %, live) on the Tools screen, saved in settings.json.
- Built in v0.11.0. Live check against the game's own graph (Quick Start Survival): 312 of 324 touching
  port pairs share a network; the other 12 are piston/drill links (skipped as mechanical), one
  adaptor/generator pair and partly built blocks. Real pairs sit ≤ 0.05 m apart (tolerance 0.1 m). A
  near miss needs the faced block's own free port within 0.5 m (2 hits world-wide); "faces a conveyor
  block" alone was noisy (tubes running past ports). Ports sit up to ~0.15 m inside the face, so the
  outward cell is taken past the nearest face of the block's cell box.
- Next: ghost mechanically attached subgrids too (wheels, piston/rotor tops), using Home Grid's group.

### Section view

- Functional blocks: hide whole blocks past the plane with the Visible flag.
- Armour: a sector straddles the plane, so per-block cuts need the armour mesher to skip
  cut cells (filter its geometry input and re-mesh the affected sectors). Next research
  step: the input to `ArmorRenderSector.ProcessGeometry` and how to trigger a re-mesh.
  Fallback: hide sectors wholly past the plane and ghost the straddling ones (8 m steps).
- Slab mode (two planes), plane from the camera-facing axis like plane nudge, ±1 cell.

## Controls

Implemented in v0.1.1. A Harmony postfix on `BlockPlacerEntityComponent.BlockPlacerActive`,
a per-frame job, records only a timestamp. A UI-thread timer polls
`InputDeviceManager.Keyboard` every 30 ms, then fires an action on the press
edge, but only if the placer ran in the last 250 ms. Actions run on the UI
thread, like the screen's buttons. The defaults use `Ctrl+Alt` and still need
checking against SE2's keybinds.

**Startup rule (precaution):** never touch Avalonia, including
`Dispatcher.UIThread` and `DispatcherTimer`, from the plugin constructor.
`Dispatcher.UIThread` is created on first access. Before the game registers
its dispatcher, that first access falls back to a `NullDispatcherImpl` (seen
in the Avalonia IL). v0.1.2 starts the hotkey timer from the block placer's
`Init` hook. **Correction:** this was first blamed for the v0.1.1 boot freeze.
A later freeze (v0.2.0, with no constructor Avalonia access) has the
**identical** stack, and its dump shows no plugin, Harmony or Avalonia frames.
The render thread is waiting in `SwapChain.Resize` →
`FlushAllQueuesAndWaitCpu` for a GPU fence that never signals, and the main
thread waits on it in `FrameData.UpdateData.OverflowGate`. So the boot freeze
is an intermittent render/GPU hang at the main menu, and its link to the plugin
is unproven.

Planned chords:

Defaults use only keys that vanilla gameplay leaves unbound, because vanilla
matches its key binds whatever modifiers are held. As of SE2 4.0.0.3169 the
only free letters are I, N and O. Further tools will need non-letter keys
(for example Insert, F3, F10, OemPlus or OemMinus) or the screen.

- `Ctrl+Alt+N` Symmetry to CoG · `Ctrl+Alt+Shift+N` clear
- `Ctrl+Alt+O` Home Grid · `Ctrl+Alt+Shift+O` Return
- `Ctrl+Alt+I` open Build Tools
- `Ctrl+Shift+N` Symmetry to CoR
- `Ctrl+Alt+;` mark A/B · `Ctrl+Alt+Shift+;` clear · `Ctrl+Alt+'` midpoint → symmetry · `Ctrl+Alt+/` clear width · `Ctrl+Alt+Shift+/` readout
- `Ctrl+Alt+\` asymmetry finder (live toggle)
- `Ctrl+Alt+=` / `-` nudge the facing plane ½ cell (Shift: 1 cell)
