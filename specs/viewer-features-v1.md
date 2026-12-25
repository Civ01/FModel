# FModel viewer features — spec

Refreshed 2026-12-25. Describes what's built on `feature/bp-graph` and why. This file lives in Civ01/FModel (`specs/`);
the claude.ai project holds a copy at the same path. **Edit the repo file first**, then update the copy.
Ideas not scheduled yet: `specs/proposals.md` and §8. Workspace, builds, test commands: `ENVIRONMENT.md`.

| Feature | State |
|---|---|
| Curve viewer | Done, confirmed by user 2026-11-23 |
| Ref-graph | Done, in use |
| BP graph: view, hover, copy to UE, drag nodes | Done, in use; decompiler gaps being closed with user samples (§5.9) |
| BP graph: search | Done 2026-12-25 (§5.6) |
| String table and data table viewer | Designed, samples in, not started (§9) |

## 1. Scope

Three read-only viewers inside FModel:
1. **Curve viewer** for `UCurveFloat`, `UCurveVector`, `UCurveLinearColor`.
2. **Ref-graph**: right-click "Show Ref-Graph", next to the existing "Find References".
3. **BP graph**: right-click "Show Blueprint Graph", decompiled with UEBlueprintGraphViewer's core.

Out of scope: `UCurveTable` and `FRichCurve` properties in other assets; ref-graph of native `/Script` imports, soft
references and pak/loose packages (revisit once their cost is measured); macro drill-in and bytecode
panel; saving anything back to assets.

### Repos and branches
| Repo | Branch | What |
|---|---|---|
| Civ01/FModel | `feature/bp-graph` | The only working branch; contains all three viewers. `feature/curve-viewer` and `feature/ref-graph` were merged into it and deleted (2026-12-22). |
| Civ01/CUE4Parse | `feature/fmodel-viewers` | Curve fixes (§3) + `PackageRefIndex` (§4). Submodule of FModel. |
| Civ01/UEBlueprintGraphViewer | `feature/fmodel-core` | Decompiler core as a library + fixes. Submodule of FModel. |
| Civ01/UnrealEngine | default (5.8) | Reference only |

Upstream sync: 2026-12-22 to FModel `dev` `f0206ee3`, CUE4Parse `04ed2299` (the version FModel `dev` uses). UEBlueprintGraphViewer
has nothing newer than our base (`0f1966f`). Steps in `ENVIRONMENT.md` §3.

## 2. Shared foundation

- **Drawing:** SkiaSharp through `SkiaSharp.Views.WPF`, pinned to `[2.88.9]` like FModel's other Skia packages. Nothing
  may pull SkiaSharp 3.x. No other chart/graph libraries (MSAGL was tried and dropped, §4).
- **`FModel/Viewers/Core`** (no WPF, so scenes render headless in tests and PNG export): `ViewTransform`, `AxisTicks`,
  `ViewerTheme`, `SceneImageExporter`, `Typefaces`, and the scene interfaces `IViewerScene`, `IInteractiveScene` (clickable
  items), `ISelectableScene` (Ctrl selection), `IDraggableScene` (movable items).
- **`SkiaCanvasView`** hosts a scene: wheel zooms, left/middle/right-drag pans, F or double-click on empty space fits,
  right-click without dragging opens the menu. Redraws on demand only. Logs frames ≥100 ms (at most every 5 s).
- **Split view:** a viewer opens under the asset's JSON in the same tab (`ViewerSplitPanel`); the splitter position is one
  shared user setting (`ViewerPaneHeight`). "Open in Separate Tab" and close (×) in the toolbar.
- **View models** (`FModel/ViewModels/Viewers`) own the camera, so it survives moving to another tab. Heavy work runs off
  the UI thread, which only swaps in the finished scene.
- **PNG export:** viewport or whole content at 2× resolution, saved with FModel's usual path rules. No hover cards in exports.
- `FModel.Tests` (xunit v3, not in `FModel.slnx`) covers all viewers headlessly; what each test covers and how to run them: `ENVIRONMENT.md` §4. CI: `.github/workflows/fork-build.yml`.

## 3. Curve viewer

- Opens by itself with a curve asset; tab header menu "Show Curve" brings it back after closing.
- Channels: Float 1, Vector X/Y/Z, LinearColor R/G/B/A, with a checkbox each. LinearColor also gets a gradient strip.
- Axes with ticks and grid, key dots, dashed extrapolation before the first and after the last key. Hovering a key shows
  channel, time, value, interpolation and tangent mode. Ctrl+wheel zooms time only, Shift+wheel value only.
- Values come from CUE4Parse's own `Eval`, no second implementation.
- Code: `FModel/Viewers/Curves` (`CurveAsset`, `CurveScene`). Hook: `CUE4ParseViewModel.CheckExport`.

**CUE4Parse fixes** (checked against UE 5.8.4 `RealCurve.cpp`, `RichCurve.cpp`, `CurveEvaluation.cpp`):
- `FRealCurve.CycleTime` truncated instead of floor. Broke Cycle/CycleWithOffset/Oscillate next to the key range and threw
  `OverflowException` when the first and last key share a time.
- `FRichCurve.WeightedEvalForTwoKeys`: the arrive tangent used `Cos` for the sine term.
- `FRichCurve.Eval` boundaries match UE: pre-infinity is `InTime < first key`, in range is `InTime <= last key`, constant
  keys return the next key's value at exactly its time.
- `UCurveVector` / `UCurveLinearColor` map channels by `ArrayIndex`, not property order (default channels aren't
  serialized, so later ones shifted). Missing channels become empty curves.

## 4. Ref-graph

### What it shows
- **Hard package imports between all IoStore packages** (game, engine and plugin content), both directions, read from
  container headers only: building the graph reads no `.uasset`.
- Traversal is directional per side, like UE's Reference Viewer: Both = dependency chain + referencer chain from the root.
- Imports that no mounted file provides aren't drawn; the node shows an unresolved badge.

### Options
- **Show** Referencers / Dependencies / Both; **Depth** 1–5 (default 1); capped at 2,000 nodes with a banner.
- **Radial** (toolbar and canvas menu): rings around the root. Only for a single direction; Both keeps columns.
- **Circular** None / Direct / Full chain (disabled, §8). Direct outlines in red every node that imports the root and is
  imported by it, checked against the whole index. The status line counts them, including ones not drawn.
- **All edges**, shown above 1,500 edges: by default a dense graph draws only the edge that discovered each node; hovering
  always shows all of a node's edges.
- Double-click opens the asset. Node menu: open, re-root, expand here, ref-graph in a new tab, Find References, copy
  path/name, show in explorer.

### Node colors
Name-prefix guesses first (`T_`, `BP_`, …), then the real class from each package header in the background. Above 500
uncached header reads: a log warning and a banner with Stop. Measured 0.6–2.7 ms per read.

### Code
- CUE4Parse `PackageRefIndex`: one pass over all mounted container headers, cached, rebuilt after mount/unmount. For a
  package in several containers the one providing the active file wins. `ScanForPackageRefs` ("Find References") uses it too.
- `FModel/Viewers/RefGraph`: `RefGraphBuilder` (breadth-first, never mutates a drawn graph; Expand rebuilds),
  `RefGraphLayout` (own layered layout; layers over 24 nodes wrap into sub-columns), `RefGraphRadialLayout`,
  `CircularReferences`, `AssetKinds`, `RefGraphScene`. `ViewModels/Viewers/AssetClassResolver` reads the classes.
- MSAGL was dropped because it took 11–16 s for ~1,100 nodes; the own layout takes 20–70 ms.

### Measured
- The Isle: 55k packages, index 100–300 ms. `MI_Trim_Metal_003_DN` (276 refs) Both, depth 3: 1,110 nodes, 11,749 edges, layout 28–47 ms.
- ARK: 207k packages, index 455–567 ms. `Trike_Skeleton` Both, depth 5: 1,386 nodes in 103 ms.

## 5. BP graph

### 5.1 Opening
- "Show Blueprint Graph" in the explorer (enabled only for Blueprint classes, the type the explorer already resolved), tab
  header and Search menus (enabled for any UE package; a non-Blueprint gets a message).
- Needs Settings → Serialize Script Bytecode (the error banner has a button that turns it on) and a **`.jmap`** as FModel's
  mappings file. No extra setting. No jmap → an error, never a guess (§8).
- Two parsers read the jmap: CUE4Parse's for property layouts, the decompiler's `JmapData` for functions and interfaces
  (~2–3 s once, cached per file).

### 5.2 Decompiler
- The core of UEBlueprintGraphViewer, built as `UEBlueprintGraphViewer.Core` against FModel's CUE4Parse (`CUE4ParseDir`); its
  own nested CUE4Parse is never used. The app's code stays in place, so upstream merges stay possible.
- **Decompiling must never crash FModel** (user requirement). Each call runs on its own thread with a 256 MB stack and a 30 s
  limit (120 s for the jmap); every exception becomes an error in the viewer. Calls are serialized by one lock, because the
  core keeps global state. A timed-out thread can't be stopped and holds the lock, so the next graph may time out as well.
- Macro patterns (`Macros/*.json`) are tried largest first. Matching uses a node index, which took `ABP_Dinosaur`'s event
  graph (27k nodes) from 52 s to 3.4 s. How to build new patterns: `ENVIRONMENT.md` §4.
- **Nodes the compiler splits up** (`Decompiler/NodeExpansions.cs`, after the macro patterns): Play Montage and other async nodes, AI
  Move To, Async Load Asset, Format Text, Get Data Table Row, `++`/`--`, Compare Int, a Do Once with only Reset wired, and a Select used in several
  places (its copies are merged only if their inputs are equal). Each acts only on the complete shape from the engine source.
- **Problems** carry details: leftover `Temp_*` variables with their event, what sets them and to what, and what reads them;
  unreached instructions with their type; stack traces. Full text goes to FModel's log file (up to 60 lines per problem), one
  line to the log pane, and the banner's Copy button copies the same report.

### 5.3 Drawing
- Colors follow the UE editor: pins from `GraphEditorSettings.cpp`, node titles from each node's `GetNodeTitleColor`. **Pure and
  impure nodes look different** (user requirement): pure calls green, impure blue.
- Pin shapes for exec, by-ref, containers and delegates; UE's spline tangents; no text below 0.35× zoom, plain blocks below 0.15×.
- Layout is the decompiler's own. Big event graphs come out as one tall column, so fit-to-view gets very small.

### 5.4 Toolbar and hover
- **Graph** dropdown: Event Graph + each function. Hovering a function lists its flags.
- **Hover card**: node title, class, function and owner, pure/impure, flags; pin name, direction, type in the editor's
  wording, default value, connections.
- **Flags**: a short readable list. The split (user, 2026-12-21):
  - functions, shown: Exec, Server/Client/Multicast (+Reliable, With Validation), Authority Only, Cosmetic, Static, Const, Private,
    Protected, Native, Editor Only. Hidden: Public, BlueprintCallable, BlueprintEvent, Event, HasDefaults, HasOutParms, Final, …
  - variables, shown: Replicated/RepNotify, Transient, Save Game, Config, Instance Editable, Read Only, Expose on Spawn, Private,
    Protected, Deprecated. Hidden: ZeroConstructor, IsPlainOldData, NoDestructor, …
  - Open: Native and Static are on most calls (10,133 and 6,421 of 12,920 nodes in The Isle). User is testing whether to move them.
- **Verbose flags** toggle: every flag by engine name plus the hex value, also on pins. Off for each new viewer, not saved.
- Editor metadata (Latent, Development Only, Call In Editor) isn't in cooked games, so it can't be shown.

### 5.5 Selecting and moving nodes
- Ctrl+drag selects in a box (Ctrl+Shift adds), Ctrl+click toggles, Ctrl+A all, Esc clears.
- Left-drag moves a node, or the whole selection if the node is selected; wires follow. On empty space it pans. Moved nodes
  come to the front.
- Positions aren't saved: showing another graph or Decompile Again restores the layout. Copy, PNG export and Fit use the
  moved positions.

### 5.6 Search
- **Ctrl+F** (or the toolbar's magnifier) opens a bar over the graph. Typing outlines all matches in cyan and counts them; the view
  moves only on **Enter / F3** (next) and **Shift+Enter / Shift+F3** (previous), top to bottom, wrapping around. Esc closes.
- A match is centered and zoomed in to at least 0.9×; a closer zoom is kept. Selection isn't touched.
- Filter: All, Events (also dispatchers and component events), Functions (also macros, operators, async nodes), Variables (GET/SET, own or
  another object's; "set health" finds only the SET), Components (component variables and their events).
- Case, spaces and underscores are ignored and `ReceiveX` is also "Event X", so the editor's wording finds the internal names. Function owners,
  pin names and pin values aren't searched: too many hits.
- Searches the opened graph only; it's repeated when another graph is picked. Searching all functions: §8.
- FModel's window uses F3 for the JSON finder; it leaves the key to the viewer only while the viewer has focus.
- Code: `BlueprintGraphSearch` (index of names per graph, made on the first search; 97 ms for The Isle's largest graph, 13.7k nodes).

### 5.7 Copy to the Unreal Editor
- Menu **Copy Opened Graph**; **Copy Selected Nodes** (Ctrl+C). Writes the text the editor's own Ctrl+C produces, for the UE
  version FModel has set for the game. Same version to same version is the supported case (user); others may fail.
- Version differences. Samples from 4.27, 5.6 and 5.8 confirm both sides; the exact version each change starts in comes from engine history:

| From | Change |
|---|---|
| 5.0 | `real` pins with float/double subtype, single-precision flag; `K2Node_PromotableOperator`; Construct Object's outer pin is `self` (was `Outer`) |
| 5.1 | `"/Script/CoreUObject.Class'…'"` paths and `ExportPath`. |
| 5.5 | `bDefaultsToPureFunc` (was `bIsPureFunc`); `UserDefinedStruct` in `/Script/CoreUObject` |
| 5.8 | casts carry `PureState` (before: `bIsPureCast`) |

- `K2Node_PromotableOperator` only for bool and number operands; other comparisons are plain calls, as in the editor.
- Links are written on both pins and only between copied nodes. GUIDs are deterministic; the editor replaces them on paste.
- Nodes without a known format are skipped and counted, **never guessed**.
- Exported: calls (incl. array, parent-class and commutative math), variables get/set (incl. struct members), events, custom
  events, component-bound, key, axis and Enhanced Input events, function entry/result, Branch, Sequence, Switch (int, string,
  name, enum), Select, casts, Make Struct/Array/Set/Map, Set Members in Struct, array Get, delegates (call, bind, unbind, clear),
  Spawn Actor, Construct Object, Create Widget, Timeline, Play Montage, AI Move To, async action nodes (Download Image, …), Async Load Asset /
  Class Asset, AI task nodes, Format Text, Get Data Table Row, standard macros. All confirmed with editor samples.
- Skipped in The Isle: 14 Assign and 8 temporary variables (leftovers, §5.9), 3 Switch on Enum, 3 casts, 2 legacy Input Actions.

### 5.8 Results (2026-12-25)
- Editor samples v9: 298 of 310 nodes match in 4.27, 297 in 5.6. 5.8 (groups 01-17): 263 of 276, the same misses as 5.6. Why the rest can't: `ENVIRONMENT.md` §4.
- The Isle: 717 graphs, 696 clean, 21 with warnings, 0 failed, all rendered. 28,711 nodes and 30,887 links exported (38,788 nodes
  before, when 2,865 Assign nodes and repeated Selects were still in the graphs).

### 5.9 Known decompiler gaps
15 different graphs in The Isle still have warnings (30 before the v7 samples):

| Cause | Graphs |
|---|---|
| Functions, variables or classes missing from the server archives or the jmap (mostly client-only widgets). Unknown functions get inferred pins; an unknown variable still stops the graph. | 13 |
| Unknown: a bool set true on one path and false on another (`BP_HallucinationFog`, `BP_BurrowBase`). Probably a macro from a macro library. | 2 |

### 5.10 Code
`FModel/Viewers/BlueprintGraph` (no WPF): `BlueprintDecompiler` (open, decompile, isolation, problems), `BlueprintGraphScene`,
`BlueprintGraphColors`, `BlueprintGraphTooltips`, `BlueprintGraphFlags`, `BlueprintGraphSearch`, `BlueprintClipboardExporter`. UI:
`BlueprintGraphViewerView` + `BlueprintGraphViewerViewModel`. Entry point: `CUE4ParseViewModel.ShowBlueprintGraph`.

## 6. Checks before calling something done
- Unit tests and CI pass; only SkiaSharp 2.88.9 is resolved.
- BP graph: samples don't score lower (4.27 298/310, 5.6 297/310, 5.8 263/276); the Isle run has 0 failed graphs and no fewer clean ones; macro counts don't drop.
- Ref-graph: depth 1 Referencers equals "Find References"; no `.uasset` reads while building.
- UI changes are tried in FModel itself (Wine, `ENVIRONMENT.md` §5).

## 7. Decisions
- 2026-11-19: SkiaSharp.Views.WPF 2.88.9. Viewers open under the JSON, with "Open in Separate Tab". Order: curves, ref-graph, BP graph.
- 2026-11-19: Ref-graph = hard imports between all IoStore packages, from container headers. `/Script` and soft references deferred.
- 2026-11-19: Classes resolved in the background, warning above 500 header reads.
- 2026-11-19: Work is pushed directly to the Civ01 forks.
- 2026-11-23: Ref-graph traversal is directional per side.
- 2026-11-24: Own layouts instead of MSAGL (user reported a hang at 100+ refs, depth 2+).
- 2026-12-01: Radial spread as a toggle, not automatic.
- 2026-12-16: Circular ships with Direct only; Full chain on the backburner.
- 2026-12-17: BP graph reuses UEBlueprintGraphViewer's core with our own view. jmap required, from the existing mappings setting.
- 2026-12-18: Decompiling never crashes FModel; UE editor colors; pure ≠ impure (user).
- 2026-12-18: Copy whole graph and selection in the format of the game's own UE version (user).
- 2026-12-18: Menu item enabled only for Blueprint classes in the explorer (user).
- 2026-12-21: Flags: short list + Verbose toggle, off by default and not saved, to keep FModel's settings clean (user).
- 2026-12-21: Dragging nodes, positions not saved; Shift-drag kept as a proposal (user).
- 2026-12-25: BP graph search in the opened graph first; "all functions" later. Table viewer as in §9 (user agreed to start once samples covered it).
- 2026-12-22: 5.8 samples kept as a regression check; new samples only for 4.27 and 5.6, since 5.8 adds nothing but `PureState`.
- 2026-12-22: Nodes the compiler splits up are put back in code (not JSON patterns), from the engine source plus v7 samples.
- 2026-12-22: `feature/bp-graph` replaces the two older branches (user). This spec moved into the repo.

## 8. Backburner
- **Circular: Full chain.** Flag packages in a cycle with the root through any number of hops (same strongly connected component).
  - Where: `CircularReferences.Find` case `FullChain`, `IsSupported`, and the disabled dropdown item in `RefGraphViewerView.xaml`.
  - Measured: per root (forward ∩ backward closure) 0.1 ms median, 6.3 ms worst on ARK; one Tarjan pass over the index 45 ms on ARK, 6 ms on The Isle.
  - 0.7% of ARK packages and 0.3% of The Isle's are in a cycle; the largest have 252 and 96 packages. Most members are beyond
    the drawn depth, so the "not drawn" count matters.
  - Extras: highlight the edges along the cycle; "Show cycle" to expand its members.
- **BP graph without a jmap.** Take property layouts from a usmap and infer native calls' pins from the bytecode ("Param 1").
  Without a jmap 86% of graphs fail today. Needs decompiler work.
- **Paste helper plugin for the UE editor**: postponed by the user 2026-12-18 until the plain clipboard proves insufficient.
- **One jmap parse** shared by CUE4Parse and the decompiler.
- **BP graph search in all functions** of the Blueprint: each has to be decompiled first.
- Macro drill-in, a wider layout for big event graphs.

## 9. String table and data table viewer (planned)
One table view for both, opened under the JSON like the other viewers. A string table is Key + Text; a data table is Row Name + one
column per member of its row struct (Blueprint structs: names without their `_12_<guid>` suffix).

- **Cells:** primitives, names, text, enums and small engine structs (Vector, Rotator, …) as text. Object, class and soft references: text with a
  blue circle in front that opens the asset with FModel's own navigation. Structs, arrays and maps: a cyan button that opens the details popup.
- **Details popup:** shows a struct's members, or an array's or map's elements; anything nested opens in the same popup. Back arrow and a
  clickable path (`Row_1 > Stats > Damage`). Nested data is part of the loaded table, so nothing is read for it.
- **Right-click on a cell:** to be decided (user): preview with actions below (Open, Copy path, Show Ref-Graph), or preview only.
- **Text:** click selects a cell, Ctrl+C copies it, double-click selects inside it. Column sorting and a filter box.
- **Row handles** (`DataTable` + `RowName`) jump to the row; same table: scroll there.
- **Memory:** only rows on screen have controls. Nothing referenced is loaded until its preview is opened; one preview at a time, opening another
  or closing cancels the load and frees the image; large textures are decoded at a reduced size. Sounds go to FModel's player only on Play.
- **Errors** show in the table or popup and never crash FModel.

Order: 1. table with text cells, sorting, filter (string tables complete); 2. reference icons and navigation; 3. struct/array/map popup;
4. texture preview, then audio.

**Test data.** Samples v9 (4.27, 5.6): `DT_With_Struct`, `DT_With_Struct_V2`, `DT_Composite` (64 rows, 24 columns of every kind, struct in
struct with Blueprint class references, array of structs, map, array of row handles), `ST_Test` (3 entries, Cyrillic), `ST_2000`. All load in CUE4Parse.
In 5.6 `CPPEnum` reads `None`: the sample's `global.utoc` has no Synthesis plugin, so the enum's name can't be resolved. Not a parser bug.
The Isle: 154 data tables, up to 141 rows and 10 columns. It's a server build: **no texture has pixels and no sound has data**, so previews need samples.
