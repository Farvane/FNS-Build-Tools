# \[FNS\] GRIDWORX - Build Tools

**v1.0.2.** The tools that change or move a grid follow the game's rules (see
[Survival and hosted games](#survival-and-hosted-games)); v1.0.2 adds Home
Grid, Return and the axis views to them. Validated on SE2 4.1.1.90. v1.0.0 was the first PluginHub release (the feature set of v0.14.0).
Symmetry to CoG and Home Grid are verified in-game
(single-player). An optional Pulsar Modern client
plugin for Space Engineers 2 with precision construction helpers.

v0.1 sets a grid's X, Y and Z symmetry planes to its **CoG (Center of
Grid)**, the center of the grid's block bounding box, in one click. It uses
the same replicated symmetry call as the vanilla symmetry setup and writes
nothing to disk.

Requires **Pulsar Modern**. Build Tools is not tied to one game build. It was
validated on **SE2 4.1.1.90**, and on any other build it still loads. If a
game update moved something a feature depends on, only that feature turns off,
and the Build Tools screen and the SE2 log say which one. The screen header shows
the running build. It runs on **Windows**, and on **Linux** under Steam Play
(Proton) or natively wherever Pulsar runs; the plugin is managed code with no OS
calls. Windows is the release test platform; multiplayer is not yet validated.

### Survival and hosted games

These tools change or move a grid through the game's in-process server, so they
work only in single-player or a game you host: fix asymmetry, repaint, rename,
freeze, Home Grid (and Return) and the axis views. Each one checks the game's
rules on that server before anything changes or moves, and refuses with the
reason if one fails:

| Tool | Allowed when |
|---|---|
| Fix asymmetry (apply and undo) | Creative mode, your own grid, and block placement allowed there |
| Repaint, snap to palette (and undo) | Your own grid, and painting allowed there (not in a safe zone); works in survival |
| Rename | Your own grid; works in survival |
| Freeze | Creative mode and your own grid |
| Home Grid and Return | Creative mode and your own grid; grids attached to it by rotors, pistons, hinges or connectors must not be another player's (unowned ones move along) |
| Axis views and Back from view | Creative mode |

Home Grid, Return and the views move things with the game's admin teleport.
The game's own check on that teleport lets any client use it, so Build Tools
makes the checks above itself, and refuses these moves as a client on someone
else's server, where it cannot check them.

In survival, fix asymmetry does not run: it would place finished blocks with no
components. Freeze is creative only because the game has no player action that
makes a grid static. "Your own grid" is the grid's owner as the game records it,
so another player's grid, an unowned grid or an NPC grid is refused. The
refusal applies to the whole action: a repaint or rename that touches one grid
you do not own changes nothing.

v0.2 adds **Home Grid**. It moves the grid so its CoG (or CoM) sits at world
0,0,0, squared to the world axes. Anything on its rotors, pistons, hinges and
connectors moves with it, and so do you. **Return** undoes the move.

v0.4 adds **Symmetry to CoR (Center of Room)**. It sets the planes to the center
of the enclosed room you are standing in.

v0.5 adds **measuring tools**: Tape between two blocks, Midpoint → symmetry,
clear width where you stand, and a live centerline offset readout.

v0.6 adds a live **asymmetry finder**.

v0.7 adds a **grid info panel**, **plane nudge and presets**, **axis views**
and **thrust balance**. That completes the original design backlog. See [docs/DESIGN.md](docs/DESIGN.md).

v0.10 adds **Freeze grid**: make a grid static while you build so bumping it
doesn't send it drifting off. It also drops the game-build pin and adds Linux
(Proton) support.

v0.11 adds the **conveyor view**: everything but the conveyors turns into a
ghost, each conveyor network gets its own colour, and broken or missing port
connections are outlined.

v0.12 adds the **Inspect window** (`Ctrl+Alt+Shift+F3`): **section view**,
**split preview** and **weak points**, the **leak finder**, a **conveyor
trace**, **find blocks**, **fix asymmetry** (with left/right counterparts) and
**grid stats**. The conveyor view now also covers subgrids, docked grids and
block subparts.

v0.14 adds **placement blocker marks**: when the game refuses a placement, the
blocks that are in the way are outlined.

## Install

1. Install Pulsar from <https://github.com/SpaceGT/Pulsar/releases> and run Modern.
2. Close SE2/Pulsar. Copy `FNSBuildTools.dll` and `FNSBuildTools.xml` into the
   existing `Modern/Local` directory under your Pulsar installation.
3. Enable **FNSBuildTools** in your Pulsar profile and launch SE2.

On Linux, use the same steps with the Pulsar install that launches SE2 through
Steam Play. The `Modern/Local` folder sits under that Pulsar directory, and the
settings file sits in Pulsar's configuration folder inside the Proton prefix.
The Build Tools screen shows its full path.

## Use

1. Load a world, equip any block, and look at the grid you want to edit.
2. Open the plugin's settings from the Pulsar plugin menu. The status lists the
   target grid's size per axis and its current planes.
3. Click **All axes → CoG**, or a single axis. Turn on symmetry mode in the block
   placer to see the planes.

## Grid info, nudge, presets, views and thrust (screen)

Open the Build Tools screen (`Ctrl+Alt+I`) while looking at a grid:

- **Grid info:** size in meters, block count, attached grids, and mass. It
  also shows the center-of-mass offset from the CoG on each axis, which is
  handy for spotting a heavy side.
- **Nudge:** moves the symmetry plane of the grid axis you are looking along by
  ½ cell (0.125 m) or a whole cell. + is away from you. Hotkeys work without
  the screen.
- **Plane presets:** type a name and **Save current planes**. **Apply** puts
  that set back on the target grid, and an axis that was off is cleared.
  Presets live in `settings.json` and work across grids and worlds.
- **Axis views:** Front, Back, Left, Right, Top or Bottom moves you to look at
  the grid's center from that side, square to its axes, far enough away to
  frame it. This is for reference shots in the Design Range. **Back from
  view** returns you to where you were before the first view. Like Home Grid,
  it needs creative mode in single-player or a game you host (see
  [Survival and hosted games](#survival-and-hosted-games)), and works best in
  zero gravity.
- **Thrust balance:** for each thrust direction it lists rated thrust and how
  far the center of thrust sits off the center of mass, plus the torque that
  causes. Under 5 cm reads "balanced". It covers this grid only (not
  subgrids), and direction names are the game's own thrust directions.

## Naming (merged from Smart Naming)

v0.8.0 folds **FNS Smart Naming** into this plugin. Smart Naming is deprecated
and does nothing on its own; remove it from your Pulsar profile.

1. Select blocks: equip any block, aim at a built functional block, and press
   **F** to add or remove its cyan outline. Or select blocks in Terminal →
   Control Panel and close it; the naming window uses that selection when
   nothing is selected with F.
2. Press `Ctrl+Alt+Shift+I` (or **Open naming window** on the Build Tools screen).
3. Pick a template or type location, system and function, then **Refresh
   preview** and **Apply names**. Numbering is alphabetical by current name.

First-person selection closes the Build Tools screen first, so the aim and F
are free. While it is on, doors and terminals do not respond to use; turn
selection off to use them. Applying names or unloading the plugin stops selection and clears the
highlights. Naming is independent of the symmetry hooks, so it still works when
symmetry is unsupported in a build.

Renaming needs single-player or a hosted game: the names
are written on the in-process server, the same way the vanilla Control Panel
renames a block, and only on grids you own. The SE2 log records `Server renamed N of N block(s)` and a
`Rename check` line once the new names reach your view.

## Radial menu (v0.9.0)

Press `Ctrl+Alt+F3` with a block equipped to open the radial menu. Eight sectors
sit on the outer ring: Symmetry, Measure, Grid, Nudge, Name, Check (asymmetry
finder, fix asymmetry, split preview, weak points, leak finder), Inspect
(conveyor and section view, trace, overlay off, Inspect window) and View.
Point at a wedge to highlight it and click to pick it; its actions appear on an
inner ring. Click the hub to go back a ring, or to close the menu from the top ring. Each action closes the menu first, then shows its
result as a toast.

A **Lighting** sector appears as an eighth wedge only when FNS Studio Lighting
is installed and running. It toggles that plugin's studio lighting on or off,
and with Studio Lighting 1.1 or later it lists the presets (built in first,
then your saved ones, up to nine); picking one loads it and turns studio
lighting on. The on/off switch moved here from the View sector.

Since v0.13 the outer ring shows an icon above each sector's name, and toggles
on the inner rings carry a dot that is lit while the tool is on (asymmetry
finder, centerline readout, naming selection, each overlay, studio lighting and
the preset in use). The Check ring holds Preflight check, the asymmetry finder,
fix asymmetry plan and apply, split preview, weak points, leak finder, the
construction view and (v0.14) placement blockers; **Undo last fix** moved to the Inspect window. With Studio
Lighting 1.2 the Lighting ring also has **A/B compare**.

Verified in-game (single-player). Hold-to-open and Escape to close are not
built yet.

## Inspect window (v0.12)

`Ctrl+Alt+Shift+F3` (or **Open Inspect window** on the Tools screen, or the
radial menu's Inspect sector). One overlay runs at a time; opening another
replaces it, **Overlay off** ends it. Overlays change only your view: nothing
is saved or sent, and hidden or ghosted blocks still collide. Outlines and
labels show while a block is equipped. **Ghost opacity** (0-100 %, default
25 %) applies to every overlay that ghosts and is saved as `GhostOpacity`.

### Section view

`Ctrl+Alt+Shift+Insert`. Cuts the grid you look at along the axis you face: the
plane goes through you (or the grid's middle when you are outside it) and the
half between you and the plane disappears, whole blocks at a time. **Cut /
slab** keeps a single 2.5 m deck instead. While it is on, the nudge hotkeys move
the cut (`Ctrl+Alt+=` / `-` one cell, with `Shift` one metre); the window also
has buttons, **Flip** and **Re-aim**. Armour is drawn by the game in 8 m
sectors, so armour sectors wholly past the cut are hidden and those the plane
crosses are ghosted; a cut through single armour blocks is not possible yet.
Subgrids are not cut.

### Split preview and weak points

**Split preview** follows your aim: it outlines in red what would fall off if
the aimed block went (functional blocks also pulse red), or says the grid stays
whole. **Weak points** outlines, in orange, every block that alone holds 4 or
more blocks on, with how many (grids up to 25,000 blocks). Both read contacts
from the game's cell occupancy and check mount points on each shared face; if
the mount check does not work in a game build they fall back to face contact
and say so.

### Leak finder

Stand inside a room and turn it on. If the room is sealed it says so (with its
volume). If not, the grid ghosts, a cyan line shows the shortest way out and
the gap it squeezes through is outlined red. It updates as you build, so the
line disappears when the gap is closed.

### Conveyor trace

**Trace: mark A / B**: aim at a block and mark it, then the other. The route
of port-linked blocks between them is highlighted yellow and the rest ghosts.
Without a route it shows both networks and says whether they are separate or
linked through a connector, piston or rotor (the route is not drawn across
grids).

### Find blocks

Pick a mode and type:

- **Type:** words in the block type (`cargo 150`).
- **Name:** words in a block's name (`PORT LIGHT`).
- **Colour:** `#RRGGBB` (within 6 per channel).
- **Off-palette:** a Paint Color Picker preset name, or a list of `#RRGGBB`
  colours; finds paint not in it (unpainted blocks are skipped).

Matches stay solid (highlighted cyan, armour outlined) and the rest ghosts.
**Select matches for naming** puts the functional matches in the naming
selection.

### Fix asymmetry

Set symmetry planes first. **Plan fix** outlines every missing mirror block
before anything changes: cyan for the same block, magenta (with a label) for a
left/right counterpart, red for a space that is taken or wanted by two
different blocks. Ordinary blocks are rotated the way vanilla symmetry places
them. A block whose name has `Left`/`Right` or `LH`/`RH` (such as
`HalfSlopedPanel2x1LeftHeavy250`) gets its counterpart, turned to mirror it;
the counterpart's mirror axis comes from comparing the two blocks' shapes.
**Apply fix** places the plan fully built on the server, painted like its
source, in one step (single-player or a game you host; up to 500 blocks;
creative mode and your own grid only, see
[Survival and hosted games](#survival-and-hosted-games)).
**Undo last fix** removes exactly those blocks (up to 64; keep fixes small).
**Check mirror rules** compares the rules with blocks that already have their
twin; on a ship built with vanilla symmetry, mismatches point at blocks the
rules get wrong (symmetric blocks can differ in orientation only). The live
asymmetry finder now counts a correct counterpart as a match.

Checked in game (single-player, SE2 4.0.0.3169) through test seams: every
overlay, split preview against a real split, fix asymmetry with your
`HalfSlopedPanel2x1Left/Right` and the stock curved windows (plan, apply,
undo), stats and find. The outlines, highlights and the window itself still
need a playtest.

### Grid stats

**Grid stats** (the grid you look at) or **Ship stats** (with its subgrids and
docked ships): blocks by type, PCU, mass, size and component totals, as plain
text. **Copy** puts it on the clipboard for a Workshop description.

Since v0.13 the stats end with a **resource budget** per resource (electricity
in kW, gases in L/s): what the ship can supply (generators, storage discharge,
solar at its peak) against full draw (every thruster at full thrust plus every
block's rated use). It says how much is to spare, or how short it is, and the
biggest users. Electricity flows through the whole grid, so it is one pool.
Generator and solar definitions are server-side: in a joined game they are
missing, and the stats say so.

## Inspect window additions (v0.13)

### Preflight

**Run preflight check** (or **Preflight check** on the radial's Check ring)
runs every check on the looked-at ship and lists one row each. On grids whose
bounds exceed 4 million cells it leaves out rooms, engineer access and turret
arcs (on the 2,451-block Aquila access takes 0.7 s); run those on their own. Rows: conveyors,
symmetry, weak points, construction, exhaust, turrets, resources, air leaks and
engineer access from where you stand, paint palette (the palette of your last
Off-palette find) and rooms. A row shows its issue count (✓ for none, – when not
checked, with the reason) and **Show** opens that check's view.

### Construction view

Finished, undamaged blocks ghost; unfinished blocks are highlighted yellow and
damaged ones red. The summary lists the components still needed to finish and
repair everything, from the same per-progress item list the welder uses.

### Exhaust check

Outlines each thruster's flame volume (its nozzle face pushed out by the flame
length of its effects definition) and highlights your own blocks inside it.
SE2 4.0 thruster flames do no damage; this finds flames that clip through the
hull.

### Turret arcs

For each auto-targeting turret, the field of fire (a full turn, between the
definition's minimum and maximum elevation) is sampled every 10° and each ray
marched through your grid: rays the hull blocks are drawn red and each turret
is labelled with its clear share. Then blind spots: directions 50 m beyond the
hull that no turret reaches in range with a clear line, drawn as magenta
spokes. Turret definitions are server-side: single-player or host only.

### Rooms and engineer access

**Rooms** outlines every enclosed space of the grid with its volume and size;
closed doors count as walls, spaces under 1 m³ are ignored. **Engineer access
(from here)** works out where an engineer fits (0.75 × 0.75 × 1.75 m, along any
grid axis, through open cells and doors) and pulses red the functional blocks
that are then out of tool reach (the hand tools' interaction distance). Both
sample every cell of the grid, so they update only when you press **Refresh**;
the status line says when blocks changed since.

### Snapshot

**Take snapshot** saves the looked-at grid's blocks under its name (in the
plugin's settings folder, `snapshots`). **Show changes since snapshot** then
highlights added (green), replaced or turned (yellow) and repainted (cyan)
blocks and outlines removed ones red. Grids are told apart by name only; the
snapshot warns when another grid nearby has the same name.

### Repaint

**Repaint matches** paints every block the last find matched with the colour
you type (#RRGGBB). **Snap off-palette to nearest** paints every off-palette
block of the ship with its nearest palette colour (the Off-palette find's preset
or list, else the last one used) and then checks that none is left off the
palette. Both run on the in-process server (single-player or host), up to 5,000
blocks, on grids you own and not in a safe zone; **Undo repaint** puts the
previous paint back.

## Conveyor view (v0.11)

Look at a grid and press `Ctrl+Alt+Insert` (or **Conveyor view** in the
Inspect window or the radial menu's Inspect sector). Press again to turn it off.

- **Ghosts:** armour and every block without a conveyor connection turn
  see-through. Set how see-through with the **Ghost opacity** slider in the
  Inspect window (0 % hides them, 100 % is solid; default 25 %). It changes live
  and is saved in `settings.json` as `GhostOpacity`.
- **Networks:** each separate conveyor network gets its own colour, largest
  first (blue, orange, yellow, green, ...), and the colours show through walls.
  Blocks connected to nothing pulse red.
- **Ports** (outlined while a block is equipped):
  - **Red:** two ports touch, but the game did not link them.
  - **Yellow:** they touch, but one block is still being built.
  - **Orange:** near miss. A free port faces a block whose own free port is
    close by, usually a rotated or offset block.
  - **Grey:** open end of a conveyor tube.
- The Tools screen status line sums it up, for example "6 networks: main 27
  blocks, others 14, 9, 7, 4, 3; 7 isolated blocks, 20 open ends".

Only your view changes: nothing is saved or sent, and hidden blocks still
collide. Since v0.12 the view covers the grid's subgrids (rotors, pistons,
hinges), connector-docked grids and block subparts (doors, turret heads,
wheels), and networks linked across grids share a colour. Links through pistons
and rotors are not flagged. The view follows the grids while you build.
Multiplayer is not validated.

Checked in game (single-player, SE2 4.0.0.3169, Quick Start Survival):
ghosts, live opacity, network colours through walls and restoring on toggle
off. Port outlines need an owner playtest.

## Asymmetry finder

With symmetry planes set and a block equipped, look at the grid and press
`Ctrl+Alt+\`. For every active plane, each block must have a block of the
same size at its mirrored position:

- **Red:** no mirror. A dim red ghost outline shows where the mirror belongs.
- **Orange:** a different block type sits in the mirrored spot.
- **Yellow:** same block, different paint.

Blocks that straddle a plane count as their own mirror. The finder is live. It
rescans when blocks change, when planes change, and every 3 s (which picks up
paint fixes). Press `Ctrl+Alt+\` again to turn it off. The tools screen shows
the counts. Up to 300 outlines are drawn. Mirrored *orientation* is not
checked yet, because vanilla's mirror rotations differ per block.

## Placement blocker marks (v0.14)

Turn it on with `Ctrl+Alt+Shift+\`, **Placement blockers** on the radial
menu's Check ring, or **Placement blocker marks (toggle)** on the Build Tools
screen. The choice is saved in `settings.json` as `MarkPlacementBlockers`.

While it is on, every place click the game refuses marks what is in the way:

- **Red outline and name:** a block in the way. This covers blocks of the grid
  you build on that already take the cells the new block needs, blocks of
  another grid the new block would collide with (a docked ship, a piston or
  rotor part), and moving parts of the grid you build on.
- **Yellow outline:** the cells that block shares with the new block. A block's
  cells come from its colliders, so they can reach further than its model.
- **Orange text at the spot:** the reasons that are not a block (no mount
  point, too far away, PCU limit, terrain, a projection, you standing in it).
  It fades after 8 seconds.

The marks stay until the next refused placement, which replaces them, or
clears them when no block is in the way. A blocker you remove loses its mark at
once. Turning the toggle off removes them all. Like the other outlines, they
show while a block is equipped. Only your view changes: nothing is saved or
sent.

Limits: the first block of a line or plane is checked, not the whole run.
A refused blueprint paste is checked like a block, in one go on the click; a
very large blueprint may cause a short hitch (not measured yet).
Mirrored copies in symmetry mode are not checked either: the game does not
test them before placing, it reports "some blocks not built" afterwards.
Armour of another grid is found by position inside the new block's collider
box, so a neighbouring armour block can be marked too.

Checked in game (single-player, SE2 4.0.0.3169, Quick Start Survival) by
sending the placer's own place click from a script: blocks in the cells, blocks
and armour of another grid, a piston across grids, a refused click with nothing
in the way, the saved toggle, and the outlines and names in a screenshot. Not
exercised: a moving part of the same grid (no test case in that world) and a
click from the mouse.

## Measure

With a block equipped:

- **Tape:** look at a block and press `Ctrl+Alt+;` to mark **A** (green). Look
  at another block on the same grid and press it again to mark **B** (blue). A
  line joins their centers. The label shows the center-to-center distance and
  the outer size, face to face, on each axis. A third press starts a new
  measurement. `Ctrl+Alt+Shift+;` clears the marks.
- **Midpoint → symmetry:** `Ctrl+Alt+'` puts symmetry planes halfway between A
  and B, on every axis where they differ.
- **Clear width:** `Ctrl+Alt+/` measures the free space through where you stand
  along X, Y and Z, up to 100 m each way, and draws it for 10 seconds. "Open"
  means no wall was found on one side.
- **Centerline readout:** `Ctrl+Alt+Shift+/` toggles a label above the aimed
  block showing its signed offset from each active symmetry plane.

Overlays draw only while a block is equipped, because they use the block
placer's own 3D overlay, the same one that draws vanilla symmetry planes.

## Symmetry to CoR

1. With a block equipped, stand inside an enclosed room of the grid and look at
   the grid.
2. Press `Ctrl+Shift+N`, or use **All axes → CoR** on the screen. Use
   **Corridor → CoR** to set only the two axes across the room's longest
   direction.

The room is all the empty space connected to where you stand, in 0.25 m cells.
Doors and other blocks count as walls, and an open doorway joins two rooms.
If that space leaks to the outside of the grid, CoR refuses with "not inside
an enclosed room". The planes go at the center of the room's bounding box.

## Home Grid

1. With a block equipped, look at the grid and press `Ctrl+Alt+O`, or use
   **Home grid (CoG)** or **Home grid (CoM)** on the screen.
3. The grid moves so the pivot is at 0,0,0, with the grid's axes on the world
   axes. Grids joined by rotors, pistons, hinges and connectors (the game's
   "Terminal" connection group) keep their pose relative to it. You keep your
   position relative to the grid.
4. `Ctrl+Alt+Shift+O` (or **Return grid**) puts everything back. Return works
   until the next Home.

**Moving grids.** If the grid or you are moving, Home first stops the whole
group, waits up to 3 s for everything to read still, and then moves it. Home
also stops the group again afterwards, so everything arrives at rest. Stopping
uses the game's in-process server, like the rest of Home Grid.

**Clearance.** Home refuses if another grid's bounds (plus 0.5 m) would overlap
where the group lands, and names the grid in the way. If it cannot list the
other grids, Home refuses rather than move without checking. To turn the check
off, set `"HomeClearanceCheck": false` in `settings.json`. (v1.0.1 and earlier
skipped the check on SE2 4.1.x without saying so; v1.0.2 fixes that.)

**Rules.** Home Grid and Return need creative mode and your own grid, in
single-player or a game you host; see
[Survival and hosted games](#survival-and-hosted-games). A grid docked or
attached to yours that belongs to another player refuses the whole move, and
the message names it. As a client on someone else's server, Home Grid and
Return refuse.

## Freeze grid (v0.10)

With a block equipped, look at the grid and press `Ctrl+Alt+F10`. You can also
use **Freeze / unfreeze grid** on the Build Tools screen, or **Freeze /
unfreeze** in the radial menu's Grid sector. The grid becomes static on the
spot and loses any drift, so walking into it, landing on it or ramming it with
another ship doesn't move it. Press it again on the same grid to release it.
**Unfreeze all** releases every grid you froze.

- **Attached grids:** grids on its rotors, pistons and hinges are held too.
  Its thrusters are off while it is frozen, as on a station.
- **Building:** you can add and remove blocks freely. The game's "not anchored
  to voxels" check, which normally turns a floating static grid back into a
  ship, is skipped for grids you froze.
- **Lifetime:** a freeze lasts until you release it or reload the world.
  Build Tools keeps no list on disk. A world saved with a frozen grid loads
  with that grid as the game decides, which for a floating grid means dynamic
  again, at rest.
- **Stations:** grids that are already static, such as stations and grids
  anchored to voxels, are left alone. Build Tools only unfreezes grids that it
  froze.
- **Who can freeze:** creative mode only, on a grid you own (see
  [Survival and hosted games](#survival-and-hosted-games)). The brake
  fallback below checks the same.
- **Where it works:** single-player, or a game you host. The change is made on
  the in-process server, the same way naming renames blocks. The grid info
  panel shows "Frozen by Build Tools" for a frozen grid.

If a game update changes the grid physics internals, Freeze falls back to a
**brake**: it stops the grid ten times a second. That keeps it in place, but a
hard bump can nudge it a few centimetres. The confirmation message says when
brake mode is in use.

## Hotkeys

Hotkeys work only while a block is equipped. A short message near the top of
the screen confirms each action.

| Default | Action |
| --- | --- |
| `Ctrl+Alt+N` | Set all symmetry planes to CoG (ceNter) |
| `Ctrl+Alt+Shift+N` | Clear all symmetry planes |
| `Ctrl+Alt+I` | Open the Build Tools screen |
| `Ctrl+Alt+O` | Home Grid by CoG (Origin) |
| `Ctrl+Alt+Shift+O` | Return the homed grid |
| `Ctrl+Alt+F10` | Freeze / unfreeze the target grid |
| `Ctrl+Shift+N` | Set all symmetry planes to CoR (Center of Room) |
| `Ctrl+Alt+;` | Measure: mark the aimed block A, then B |
| `Ctrl+Alt+Shift+;` | Measure: clear marks |
| `Ctrl+Alt+'` | Symmetry planes at the A↔B midpoint |
| `Ctrl+Alt+/` | Clear width where you stand |
| `Ctrl+Alt+Shift+/` | Toggle the centerline offset readout |
| `Ctrl+Alt+\` | Toggle the live asymmetry finder |
| `Ctrl+Alt+Shift+\` | Toggle the placement blocker marks |
| `Ctrl+Alt+Insert` | Toggle the conveyor view |
| `Ctrl+Alt+Shift+Insert` | Toggle the section view (the nudge keys then move the cut) |
| `Ctrl+Alt+Shift+F3` | Open the Inspect window |
| `Ctrl+Alt+=` / `Ctrl+Alt+-` | Nudge the plane you are facing ½ cell away / toward you |
| `Ctrl+Alt+Shift+=` / `Ctrl+Alt+Shift+-` | Nudge a whole cell |

Vanilla reacts to its own keys even while Ctrl+Alt is held. For example, `G` opens the block picker. The defaults therefore use keys that vanilla gameplay leaves unbound (`I`, `N` and `O`). Pick unbound keys when customizing. Modifiers must match exactly. To change a hotkey, close SE2 and edit
`settings.json` in the plugin's Pulsar configuration folder (the screen shows
the path). Set an action to `""` to disable it:

```json
{
  "HotkeysEnabled": true,
  "Hotkeys": { "SymmetryToCoG": "Ctrl+Alt+F6", "OpenBuildTools": "" }
}
```

Every chord needs Ctrl or Alt. Key names follow the game's keyboard inputs
(`A`–`Z`, `D0`–`D9`, `F1`–`F24`, ...). An invalid entry disables only that
hotkey, and the reason appears on the screen and in the SE2 log.

An even cell count puts the plane on a cell boundary, and an odd count puts it
through a cell center. Both are exact. SE2 grid cells are 0.25 m.

## In-game test checklist (v0.1)

- [x] Status shows the looked-at grid; sizes match the grid (count blocks).
- [x] All axes → CoG: planes appear centered; mirrored placement lands symmetric.
- [ ] Even- and odd-width test grids both center exactly.
- [ ] Single-axis buttons change only that axis; Clear removes all planes.
- [ ] Planes persist after save/reload. (A homed grid saved without errors.)
- [x] `Ctrl+Alt+N` with a block equipped sets the planes and shows a message that doesn't steal mouse or keyboard input. (v0.1.2 with `G` set the planes but also opened the block picker.)
- [x] Hotkeys do nothing without a block equipped, in chat, or in menus.
- [x] Vanilla does not react to `N` or `I` while Ctrl+Alt is held.
- [x] Home (CoG): grid lands centered on 0,0,0, square to the world axes; you arrive beside it as before.
- [x] Home with a rotor/piston/hinge subgrid: the subgrid moves too and stays attached (no snapping or explosion).
- [x] Home with a ship docked by connector: both move together.
- [x] Home (CoM): the pivot is the center of mass. Compare with the game's CoM indicator if one is visible.
- [x] Moving grid (and moving player): Home stops everything, then homes; group arrives at rest.
- [x] Clearance: with another grid at the origin, Home refuses and names it; nothing moves.
- [x] Return restores the grid and you.
- [x] CoR in a closed room: planes centered on the room, not the ship.
- [x] CoR in an L-shaped room / with a doorway open to a corridor: planes at the combined bounding box center.
- [x] Corridor → CoR in a long corridor: only the two cross axes change.
- [x] CoR with a hole to space, or standing outside: refuses, nothing changes.
- [x] Tape: A/B outlines, line and label appear; distances match counted blocks (0.5 m and 2.5 m blocks).
- [x] Midpoint → symmetry: plane lands halfway; mirrored placement from A lands on B.
- [x] Clear width: lines and labels in a corridor match its width/height; "open" when facing space.
- [x] Centerline readout: offsets read 0.00 on the plane and ± either side.
- [x] `;` `'` `/` with Ctrl+Alt do not trigger anything vanilla.
- [ ] Asymmetry: a symmetric ship reports "every block has its mirror".
- [ ] Remove one block: its mirror turns red with a ghost where it was; re-adding it clears both.
- [ ] Swap a block type / repaint one side: orange / yellow outlines appear and clear when fixed.
- [ ] Grid info: size/blocks match; mass and CoM offset appear on a ship, "static grid" on a station.
- [ ] Nudge: facing each axis moves that plane ½ / 1 cell the expected way; facing an axis with no plane refuses.
- [ ] Presets: save, apply to another grid, delete; survives a game restart.
- [ ] Views: each of the six views frames the ship from the right side; Back from view returns you.
- [ ] Thrust balance: a symmetric thruster layout reads balanced; adding one off-center thruster shows an offset.
- [ ] Freeze: a drifting grid stops dead; walking into it, landing on it, and ramming it with a small ship do not move it.
- [ ] Freeze: removing blocks, including near the first block placed, keeps it frozen; adding blocks too.
- [ ] Freeze: a rotor/hinge subgrid stays held; thrusters do nothing; Unfreeze restores thrust and lets it move.
- [ ] Freeze refuses on a station or a voxel-anchored grid, and Unfreeze never touches one.
- [ ] Freeze, save, reload: the grid loads dynamic and at rest (confirms the freeze is session-only).
- [ ] Build Tools loads on a game build other than 4.1.1.90; the header shows "validated on 4.1.1.90".
- [ ] Survival: Apply fix, Undo fix, Freeze, Home Grid, Return and the views refuse with "creative mode only"; Repaint and Rename work on your own grid.
- [ ] Another player's grid (or an unowned grid): every tool that changes or moves a grid refuses with "not your grid" and changes nothing.
- [ ] Home Grid with a rotor subgrid and a ship docked by connector, all yours: everything moves together.
- [ ] As a client on someone else's server: Home Grid, Return and the views refuse and nothing moves.
- [ ] Linux (Proton): the plugin appears in Pulsar, loads, and the hotkeys work.
- [ ] Not tested yet: a dedicated server or a multiplayer client.

## Vanilla mod (needs -loadScripts)

**FNS Build Tools** is this plugin, with the same tools, as a scripted Space Engineers 2 mod: no Pulsar needed. It is
**script-only**: SE2 runs mod scripts only when started with the `-loadScripts` launch option (Steam > Space
Engineers 2 > Properties > Launch options). Without it the mod does nothing. Validated on SE2 4.1.1.97 (mod v1.1.1).

### Use

**Ctrl+Alt+F3** opens the FNS radial (the plugin's chord: the mod stays idle while the plugin is loaded):

- **Symmetry:** all axes, X, Y or Z to the grid center; all axes or corridor to the room center; clear; plane presets (window).
- **Measure:** mark A / B, midpoint to symmetry, clear width here, centerline readout, clear marks, blocker marks (what stops a placement).
- **Grid:** grid info (window, with thrust balance and the block and component list), Home (by grid center or center of
  mass), Return, freeze / release, release all.
- **Nudge:** the plane you face, ±½ cell or ±1 cell.
- **Inspect:** the Inspect window (preflight check, every view, snapshots), and the common views: conveyor view and trace,
  section view, split preview, leak finder, asymmetry finder, view off. A color key on screen explains the running view.
- **Edit:** the Edit window (find blocks, repaint, match to a palette, fix asymmetry; changes can be undone) and the naming tools.
- **View:** front, back, left, right, top, bottom, back from view.
- **Lighting:** with FNS Studio Lighting (plugin or mod) running.
- **Settings:** hotkeys, see-through blocks, Home Grid clearance check, debug logging.

Tools act on the grid under the crosshair, with or without a block equipped, and outlines and labels show with empty
hands too. Home Grid, Return, the views and Freeze follow the same rules as the plugin (see
[Survival and hosted games](#survival-and-hosted-games)), checked on the in-process server before anything moves.
Settings live in `%AppData%\SpaceEngineers2\FNS\BuildTools\settings.json`; `PlanePresets` and `GhostOpacity` keep
the plugin's format.

### How the mod differs from the plugin

Every tool is in the mod. It has one hotkey for the radial and one for selecting blocks to name, instead of a hotkey per
action, and placement blocker marks react to the left mouse button only.
Freeze is kept by re-freezing once a second (the plugin blocks the game's anchoring test with Harmony). See
[docs/VANILLA_MOD.md](docs/VANILLA_MOD.md) for the parity table and tests. Multiplayer has not been validated.

### Source

`vrage3-project/` is a `mod_snapshot` of the Mod Hub project (FNS Dev MCP), with the scripts in
`vrage3-project/Scripts/Client/BuildTools/` and the FNS mod UI kit in `Scripts/Client/FnsModUi/` (synced from FNS Dev
MCP `kits/mod-ui`, never edited here). `Scripts/Client/BuildTools/Shared/` holds copies of game-free plugin files
(`GridMath`, `Measure`, `RoomFill`, `Asymmetry`, `Section`, `Analysis`, `Look`): the plugin's `ClientPlugin` copies are
the master; change them there, run the unit tests, then copy. The scripts use VRage and CoreLib only, so Keen's SDK
Builder can build the project. The mod is published with FNS Dev MCP `workshop_publish`, never from Mod Hub (Mod Hub
uploads leave `Scripts/` out). `workshop/` holds the Workshop text, preview and its render recipe.

## Development

Requires the installed game assemblies and .NET 10 SDK:

```powershell
.\build.ps1 -Game2Path 'path-to-your-SE2-Game2-directory'
```

On Linux, with PowerShell 7 and the .NET 10 SDK, point it at the Steam Play
install:

```sh
pwsh ./build.ps1 -Game2Path ~/.steam/steam/steamapps/common/SpaceEngineers2/Game2
# or without PowerShell:
dotnet build ClientPlugin/FNSBuildTools.csproj -c Release -p:Game2Path=$HOME/.steam/steam/steamapps/common/SpaceEngineers2/Game2
```

`build.ps1` runs the game-independent unit tests, then builds a Release DLL and package
under `artifacts/`. Nothing is deployed or published automatically. Source is
MIT licensed. See `THIRD-PARTY-NOTICES.md`.

This is a community plugin, not an official Keen Software House product.
