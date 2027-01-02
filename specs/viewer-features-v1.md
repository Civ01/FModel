# FModel viewer features — spec

Refreshed 2027-01-02. Describes what's built on `feature/bp-graph` and why. This file lives in Civ01/FModel (`specs/`);
the claude.ai project holds a copy at the same path. **Edit the repo file first**, then update the copy.
What's open and ideas for later: `specs/TODO.md`. Workspace, builds, test commands: `ENVIRONMENT.md`.

| Feature | State |
|---|---|
| Curve viewer | Done, confirmed by user 2026-11-23 |
| Ref-graph | Done, in use |
| Ref-graph: select and export | Done 2026-12-27: selection, raw, converted, full chain, selected only (§12) |
| BP graph: view, hover, copy to UE, drag nodes | Done, in use; decompiler gaps being closed with user samples (§5.9) |
| BP graph: search | Done 2026-12-25 (§5.6) |
| BP graph: without a `.jmap` | Done 2026-12-29 (§5.12) |
| BP graph: Go to Definition, Back | Done 2026-12-29 (§5.13) |
| BP graph: owner on hover, member list | Done 2026-12-27, confirmed by user 2026-12-28 (§5.4, §5.11) |
| String table and data table viewer | Done 2026-12-25, in use (§9) |
| Struct and enum layout | Done 2026-12-25, confirmed by user 2026-12-28 (§10) |
| Widget Blueprint preview | First version 2026-12-26: layout, images, text; in use, black `WBP_Title` confirmed fixed (§11) |

## 1. Scope

Six read-only viewers inside FModel:
1. **Curve viewer** for `UCurveFloat`, `UCurveVector`, `UCurveLinearColor`.
2. **Ref-graph**: right-click "Show Ref-Graph", next to the existing "Find References".
3. **BP graph**: right-click "Show Blueprint Graph", decompiled with UEBlueprintGraphViewer's core.
4. **Table viewer** for string tables and data tables, also composite ones (§9).
5. **Layout** of Blueprint structs and enums (§10).
6. **Widget preview**: right-click "Show Widget Preview", a picture of a widget Blueprint (§11).

Out of scope: `UCurveTable` and `FRichCurve` properties in other assets; ref-graph of native `/Script` imports, soft
references (revisit once their cost is measured) and pak/loose packages (every asset would have to be read); macro drill-in and bytecode
panel; saving anything back to assets.

### Repos and branches
| Repo | Branch | What |
|---|---|---|
| Civ01/FModel | `feature/bp-graph` | The only working branch; contains all viewers. `feature/curve-viewer` and `feature/ref-graph` were merged into it and deleted (2026-12-22). |
| Civ01/CUE4Parse | `feature/fmodel-viewers` | Curve fixes (§3) + `PackageRefIndex` (§4). Submodule of FModel. |
| Civ01/UEBlueprintGraphViewer | `feature/fmodel-core` | Decompiler core as a library + fixes. Submodule of FModel. |
| Civ01/UnrealEngine | default (5.8) | Reference only |

Upstream sync: 2026-12-26 to FModel `dev` `0c760dfd`, CUE4Parse `158f7469` (the version FModel `dev` uses). UEBlueprintGraphViewer
has nothing newer than our base (`0f1966f`). Steps in `ENVIRONMENT.md` §3.

### Our changes in upstream's files
Kept small, so that merges stay easy: our code goes into files of its own, upstream's only call it.
- **FModel:** `CUE4ParseViewModel.Viewers.cs`, `TabControlViewModel.Viewers.cs`, `SearchView.Viewers.cs`, `MainWindow.SidePanel.cs` are the other halves of upstream's classes (`partial`);
  `Views/Resources/Viewers.xaml` has our icons and the view of each viewer. Still in upstream's files: the menu items (3 XAML files) with their commands, and a few calls.
- `TabItem.SoftReset` and the three ways to close tabs call `ReleaseViewers`. Don't replace that with events: opening the same asset again in a tab doesn't raise any, and its old viewer would stay.
- **CUE4Parse:** the curve fixes (§3, already in upstream's `master`), the cached `PackageRefIndex` with two lines in `ScanForPackageRefs` (§4), and names for imports that aren't in the archives (`IoPackage.MissingImports.cs`).
  Since 2026-12-30 also 9 lines that keep what it used to drop: why reading an object stopped (`UObject.ReadError`), and which keys a map or set removes from its parent's.
  Since 2027-01-01 `FPropertyTag.StructContainers.cs`, called from `UObject.DeserializePropertiesTagged`: from 4.25 to 5.3 a map or set of structs doesn't say which struct, so one that couldn't be read is read again with the type its
  class declares (colors in Sandfox's `TimeOfDayColor`). FModel's JSON has those values too. What can be read without it isn't touched.

## 2. Shared foundation

- **Drawing:** SkiaSharp through `SkiaSharp.Views.WPF`, pinned to `[2.88.9]` like FModel's other Skia packages. Nothing
  may pull SkiaSharp 3.x. No other chart/graph libraries (MSAGL was tried and dropped, §4).
- **`FModel/Viewers/Core`** (no WPF, so scenes render headless in tests and PNG export): `ViewTransform`, `AxisTicks`,
  `ViewerTheme`, `SceneImageExporter`, `Typefaces`, and the scene interfaces `IViewerScene`, `IInteractiveScene` (clickable
  items), `ISelectableScene` (Ctrl selection), `IDraggableScene` (movable items).
- **`HoverCard`** draws the card next to the pointer for the ref-graph and BP graph. `IDelayedHoverScene`: the canvas opens the card once the pointer has rested for 500 ms.
- **`SkiaCanvasView`** hosts a scene: wheel zooms, left/middle/right-drag pans, F or double-click on empty space fits,
  right-click without dragging opens the menu. A resized view fits again until the user pans or zooms. Redraws on demand only. Logs frames ≥100 ms (at most every 5 s).
  If drawing fails, the canvas shows the reason and logs it once, for every viewer (2026-12-30); before, it would have been FModel's "Fatal Error" box.
- **Split view:** a viewer opens under the asset's JSON in the same tab (`ViewerSplitPanel`); a dragged splitter
  stays for all tabs until FModel closes, it isn't saved (user, 2026-12-28). "Open in Separate Tab" and close (×) in the toolbar.
- **View models** (`FModel/ViewModels/Viewers`) own the camera, so it survives moving to another tab. Heavy work runs off
  the UI thread, which only swaps in the finished scene.
- **`ViewerViewModel.Release`** is called when a tab closes or its viewer is replaced, for viewers that hold images. A closed viewer the tab can bring back keeps them.
- **PNG export:** viewport or whole content at 2× resolution, saved with FModel's usual path rules. No hover cards in exports.
- `FModel.Tests` (xunit v3, not in `FModel.slnx`) covers all viewers headlessly; what each test covers and how to run them: `ENVIRONMENT.md` §4. CI: `.github/workflows/fork-build.yml`.

## 3. Curve viewer

- Opens by itself with a curve asset; tab header menu "Show Curve" brings it back after closing.
- Channels: Float 1, Vector X/Y/Z, LinearColor R/G/B/A, with a checkbox each. LinearColor also gets a gradient strip.
- Axes with ticks and grid, key dots, dashed extrapolation before the first and after the last key. Hovering a key shows
  channel, time, value, interpolation and tangent mode. Ctrl+wheel zooms time only, Shift+wheel value only.
  Keys of several channels at the same place are all on the card. Weights and the arriving tangent after a cubic key are there too.
- Values come from CUE4Parse's own `Eval`, no second implementation.
- **Several curves in one asset** (a Blueprint has one for each timeline track): a list in the toolbar, since 2026-12-30; before, only the first one showed. A link to one of them opens that one. If FModel's "Preview Worlds" is on, its 3D view of
  the Blueprint comes first and the curves don't show.
- **A channel that can't be read** isn't drawn; the plot, the checkbox and FModel's log say so. Until 2026-12-30 it looked like a curve without keys, a flat line at 0. The engine stores channels without keys as well, so a missing one is always a problem.
- **Alpha without keys is 1**, as in the engine (all 7 color curves in the small games; it said 0 until 2026-12-30). Fit leaves channels without keys out if others have some.
- **The strip has the asset's color adjustments** (`AdjustHue`, `AdjustSaturation`, …), as in the editor and the game; the lines are the channels themselves. No curve in our games uses them; the formula is the engine's, not tried on a real one.
- Fit only adds room to constant curves; before, changes much smaller than the values looked flat.
- Code: `FModel/Viewers/Curves` (`CurveAsset`, `CurveScene`). Hook: `CUE4ParseViewModel.CheckExport`.

**CUE4Parse fixes** (8 lines; upstream has exactly the same since 2026-12-28, `9963e389` (#517), so they stop being ours with the next sync). Confirmed by the user with six assets made in 4.27 (2026-12-28), and checked against the engine's own code, compiled for 14 versions from 4.20 to 5.8:
- `FRealCurve.CycleTime` truncated instead of floor. Broke Cycle/CycleWithOffset/Oscillate next to the key range and threw `OverflowException` when the first and last key share a time.
  The engine has had floor in every version since 4.20.
- `FRichCurve.WeightedEvalForTwoKeys`: the arrive tangent used `Cos` for the sine term.
- `CubicCurve2D.SolveCubic`: "nearly zero" is 1e-8 in the engine, CUE4Parse's helper has 1e-4 by default. Made some weighted curves wrong, by up to half their value.
  Only `FRichCurve.WeightedEvalForTwoKeys` calls it; the helper itself is unchanged. `Eval` is used by our viewer, the 3D viewer's animation timeline and DBD's procedural maps, not by JSON or exports.
- `UCurveVector` / `UCurveLinearColor` take the channel from `ArrayIndex` instead of the property's position. No effect seen so far: all 2,708 channels in Sandfox and The Isle are stored, also empty ones.

| 1.74 million samples of random curves | 4.23 | 4.27 | 5.6 / 5.8 |
|---|---|---|---|
| Differ from the engine | 0 (without weighted ones) | 157 | 967 |

Known differences, all left as CUE4Parse has them because `Eval` doesn't know the game's version:
- **Up to 4.25 the engine ignores tangent weights**, CUE4Parse always applies them.
- **Two keys at the same time at the very start or end** (4 of 2,771 curves in three games, e.g. `ATT_Troodon_CloseRoarDistance`): exactly at that time 5.2+ takes the inner key, older versions and CUE4Parse the outer one.
- An earlier fix that followed 5.8 there is gone: it was wrong for UE4, and weighted curves dropped to their first value on the last key.

Tested on all 828 curve assets of six sources (`ENVIRONMENT.md` §4).

## 4. Ref-graph

### What it shows
- **Hard package imports between all IoStore packages** (game, engine and plugin content), both directions, read from
  container headers only: building the graph reads no `.uasset`.
- Traversal is directional per side, like UE's Reference Viewer: Both = dependency chain + referencer chain from the root.
- Imports that no mounted file provides aren't drawn; the node shows an unresolved badge.
- **Every reference of a drawn node is either an edge or in one of its badges.** Until 2026-12-30 only imports leading away from the root were drawn: 41 of `WBP_MainMenu`'s (Wild Omission) between two drawn nodes were missing, some without
  any badge. UE's Reference Viewer leaves those out too; an option for that is in `TODO.md`.
- **What can't be shown is said** (2026-12-30), in the status line and with reasons in FModel's log:
  - "3 of unknown type": assets whose class can't be read; the Type filter doesn't find them. They're tried again once other mappings are loaded, before not until a restart.
  - "1 archive can't be read": damaged, or without the header that lists the imports. One of those used to stop the graph for the whole game. Find References (upstream's) still fails then.
  - "2 archives not loaded": usually for lack of a key; what they reference isn't known.
- Opens also when the asset itself can't be shown as JSON (no mappings, damaged), as it only needs the headers. Until 2026-12-30 it didn't.

### Options
- **Show** Referencers / Dependencies / Both; **Depth** 1–5 (default 1); capped at 2,000 nodes with a banner. With Both, up to a quarter of them is kept for the referencers.
- **Radial** (toolbar and canvas menu): rings around the root. Only for a single direction; Both keeps columns.
- **Circular** None / Direct / Full chain. Direct outlines in red every node that imports the root and is imported by it; Full chain every node in any cycle with the root, however many
  packages it goes through (same strongly connected component). Both are checked against the whole index, whatever the depth. The status line counts them, including ones not drawn.
  - Useful at depth 1 already: a neighbour that only leads back over others isn't "Direct" (`BP_AquaticInteraction`: 0 direct, 5 in the full chain, 4 of them drawn at depth 1, all at 2).
  - Checked against Tarjan's algorithm for every package: The Isle (55,435; 147 in a cycle, largest group 100, mostly sound classes) and Wild Omission (4,812; 3). 0.01 ms on average, under 0.1 s at worst.
- **Type** dropdown: the classes in the graph with their number (Texture2D (5)). Picking one dims all other nodes; what leads to the matches from the root (say, a
  material on the way to a texture) stays half visible, with its edges. Nothing moves or disappears; hovering a node shows its neighbours as usual. The list fills
  while classes are read; the choice stays through new depths, directions and roots, and isn't saved. Only finds what's within the depth.
  - **Hide filtered** (next to it, only there with a type picked): leaves the dimmed nodes out and lays the rest out anew. The root and what leads from it to a match stay (half visible), or
    matches would hang in the air. The status line says "15 of 230 nodes". `ABP_Hypsilophodon` at depth 2, SoundCue: 8 matches, 6 on the way, the root.
  - Where the classes of new nodes are still being read, the graph is laid out once more when they're known, not in between. Hidden nodes aren't selected and so not exported; "Full Chain" still takes everything a
    node depends on. The +N badges still count all references that aren't in the graph itself.
- **Hover card:** when the pointer rests on a node for half a second, a card shows the full path (as Copy Path gives it, wrapped at slashes if long) and the container
  the package is read from (`pakchunk2-WindowsServer.utoc`; with patches, the one that wins). It stays put until the pointer leaves the node; clicks and the wheel close it.
- **Assets stored in several archives** (user, 2026-12-28) are one node with a violet **×2**, as references go to the package and not to one of its copies. The hover card lists the archives with each copy's size,
  the one the game reads first. Open Asset, exports and the node's own references use that copy.
  - **Which one the game reads** (engine source, the same in 4.27, 5.6 and 5.8): the archive with the higher order (`_P` patches), else the one whose name comes first, as containers are mounted from Z to A and the last one
    wins. FModel itself takes whichever it mounted last, which can change from start to start.
  - The Isle: 2,338 of 55,435 packages are in `pakchunk1` and `pakchunk2`, all byte for byte the same.
  - Not shown: if a patch changes an asset's references, only the patched ones are in the graph. Find References lists the outdated copy too.
- **All edges**, shown above 1,500 edges: by default a dense graph draws only the edge that discovered each node; hovering
  always shows all of a node's edges.
- Double-click opens the asset. Node menu: open, re-root, expand here, ref-graph in a new tab, Find References, copy
  path/name, show in explorer.

### Node colors
Name-prefix guesses first (`T_`, `BP_`, …), then the real class from each package header in the background. Above 500
uncached header reads: a log warning and a banner with Stop. Measured 0.6–2.7 ms per read. The class is that of the export named like the file, else of the
first export that isn't inside another one.

### Code
- CUE4Parse `PackageRefIndex`: one pass over all mounted container headers, cached, rebuilt after mount/unmount. For a
  package in several containers it takes the one the game reads and remembers the others (`GetCopies`).
- `ScanForPackageRefs` ("Find References") is upstream's own and lists a package once per archive, which modders need to know (user). Only the asset's ID comes from its entry instead of loading it: works without mappings, 2 ms
  instead of about 40. Same results as upstream's for every 100th package of The Isle, archives included.
- `FModel/Viewers/RefGraph`: `RefGraphBuilder` (breadth-first, never mutates a drawn graph; Expand rebuilds),
  `RefGraphLayout` (own layered layout; layers over 24 nodes wrap into sub-columns), `RefGraphRadialLayout`,
  `CircularReferences`, `AssetKinds`, `RefGraphScene`, `AssetClassResolver` (reads the classes), `ConvertibleAsset` (what Convert takes of a package).
- MSAGL was dropped because it took 11–16 s for ~1,100 nodes; the own layout takes 20–70 ms.

### Measured
- The Isle: 55k packages, index 100–300 ms. `MI_Trim_Metal_003_DN` (276 refs) Both, depth 3: 1,110 nodes, 11,749 edges, layout 28–47 ms.
- ARK: 207k packages, index 455–567 ms. `Trike_Skeleton` Both, depth 5: 1,386 nodes in 103 ms.

## 5. BP graph

### 5.1 Opening
- "Show Blueprint Graph" in the explorer (enabled only for Blueprint classes, the type the explorer already resolved), tab
  header and Search menus (enabled for any UE package; a non-Blueprint gets a message).
- Needs Settings → Serialize Script Bytecode (the error banner has a button that turns it on) and a **`.jmap`** as FModel's
  mappings file. No extra setting. Other mappings (`.usmap`, or the ones FModel downloads) work too, with less detail: §5.12.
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
  Move To, ability tasks, Async Load Asset, Format Text, Get Data Table Row, `++`/`--`, Compare Int, a Do Once with only Reset wired, and a Select used in several
  places (its copies are merged only if their inputs are equal), interface messages, Create Drag & Drop Operation, Do N, ForEach over an enum, a call on an array of targets, Add Component. Each acts only on the complete shape from the engine source.
  - **Message** (a call on any object, which does nothing if that doesn't implement the interface) compiles to a cast, the call, and a reset of every output if the cast fails, all going on at the same place. Only that whole
    shape becomes one node. A cast that leads elsewhere when it fails was placed by hand and stays.
  - **A call on an array of targets** compiles to a loop over it. That exact loop, counted by a temporary of the compiler, becomes one call again, since 2026-12-29: 17 graphs of Ultra Dynamic Sky and Weather (one went from 23 nodes to 7), also in Sandfox and Lotto.
  - **Add Component** (2027-01-02, samples 34 and 36): "Add Component by Class" and the ordinary "Add Static Mesh Component" with its template. Blueprints can't call the functions behind them (`AddComponentByClass`, `AddComponent`) in another way,
    so each call is that node: 10 and 57 in our games. If the component has Expose on Spawn variables, the compiler makes it Add, one "Set … Property by Name" for each, and Finish Add Component; those go back into the node as inputs (2 in The Isle).
  - **Setting a replicated variable** (2027-01-02): the compiler puts `FlushNetDormancy` before it, and `MarkPropertyDirtyFromRepIndex` (push model) and the call of its OnRep function after it. In the editor that's one node, and here too: "SET w/ Notify" if it
    has an OnRep function, which the hover card names and Go to Definition leads to. 596 nodes less in The Isle.
  - **Resolve and Make Soft Reference** (2027-01-02): the library's conversion, with the cast to the reference's own class that comes with it. A cast to another class was placed by hand and stays. 86 in The Isle, 20 in Sandfox.
- **Calls of the parent's function** ("Parent: ReceiveBeginPlay", 2027-01-02) are a node of their own, in the editor's color for it: a direct call of a function that isn't final, or without a .jmap one on self of a function this Blueprint overrides. Both rules give
  the same 401 in Sandfox; 350 in The Isle. Before, nothing showed that they aren't calls of this Blueprint's own version.
- **A Select or constant shared by several nodes** is also recognised if one of them is a macro (Is Valid), or if a pure function takes the constant by reference (Find on a map); and a loop over an array that a Select picks is For Each Loop again (2027-01-02, four graphs).
- **A pure node that several nodes use is one node** (user, 2027-01-02). The compiler evaluates it again for each of them, and we drew it once per use. Each time the result goes into the same local variable, and the compiler gives every pin of a placed node a
  name of its own (`FNetNameMapping::MakeValidName`), so copies with the same variable were one node; two nodes placed by hand have two variables and stay two (`NodeExpansions.MergeCopies`). 3,538 nodes less in The Isle, 394 in Sandfox.
  - Checked by writing out the full expression behind every input of every executed node, before and after: identical in all 3,826 graphs of three games.
  - **Getters of variables** have no such variable, so whether one or several were placed isn't known; each use keeps its own, which is also easier to read.
- An argument that is `self` is hidden only where the editor's node hides it (world context, owning ability or task owner). Until 2026-12-29 a first argument always was, so "Get Display Name" of self looked unconnected
  and lost its Self when copied (about 260 calls in The Isle).
- **Enum values** (`Decompiler/EnumValues.cs`): the bytecode has only numbers. They're shown by name, also in comparisons ("A == AS_None" instead of 84) and as the cases of Switch on Enum and the inputs of a Select. C++ enums are in the mappings; a Blueprint
  enum is loaded for it and shows the names given in the editor. A number without a name stays one. Until 2026-12-29 nearly all were numbers (1,863 inputs in The Isle, now 46).
- **Ways that join**: when a second path runs into code that already has its node, it's wired to exactly the pin that led there first (`GlobalDecompilerContext.ExecBefore`), after all nodes exist. Until 2026-12-29 it took the nearest
  node, which lost or misplaced wires in 41 graphs of The Isle and 9 of Sandfox (a Branch leading to itself, for example).
- **Nothing is dropped silently**: a Timeline that's never played, or nodes behind an output that doesn't exist, are drawn on their own. The layout used to delete them. Only pure nodes that nobody reads are left out.
- **Make Struct in UE5**: conversions between float and double come between the members' values; the node ended at the first one and lost the rest (106 members in 32 graphs of The Isle, Make LinearColor among them).
- **Input events**: values such as Key go through temporaries, which are tied to their event before anything is decompiled, as several events can run into the same code. An axis key (Mouse X) has one output, not Pressed and Released (until 2026-12-29).
  Debug Key is known since 2026-12-29. A kind of binding we don't know becomes an ordinary event with a warning; before, the whole Blueprint couldn't be opened (`SFPlayerControllerBP`).
- Numbers are written with a decimal point whatever Windows uses. On a PC set to a decimal comma they had one, in the copied text too.
- **Problems** carry details: unconnected `Temp_*` variables with their event, what sets them and to what, and what reads them;
  unreached instructions with their type; stack traces. Full text goes to FModel's log file (up to 60 lines per problem), one
  line to the log pane, and the banner's Copy button copies the same report. The same goes for Blueprints that can't be opened and graphs that fail, since 2026-12-29; before, those reached only the log file.

### 5.3 Drawing
- Colors follow the UE editor: pins from `GraphEditorSettings.cpp`, node titles from each node's `GetNodeTitleColor`. **Pure and
  impure nodes look different** (user requirement): pure calls green, impure blue.
- Pin shapes for exec, by-ref, containers and delegates; UE's spline tangents; no text below 0.35× zoom, plain blocks below 0.15×.
- A pure node is left of everything that uses it (2027-01-02). Before, its column came from the first user found, and about 1,700 wires in The Isle ran backwards, across half the graph at times.
- Layout is the decompiler's own. Big event graphs come out as one tall column, so fit-to-view gets very small.

### 5.4 Toolbar and hover
- **Graph** dropdown: Event Graph + each function. Hovering a function lists its flags.
- **Hover card**: node title, class, function and owner, pure/impure, flags; pin name, direction, type in the editor's
  wording, default value, connections.
- **Owner** (also on a variable's own pin): C++ classes with their module ("Actor (Engine module)"), Blueprints with their path, or "this Blueprint".
  - Variable, dispatcher, component event: *Declared in*. Local variables name their function.
  - Call: *Declared in*, and *Target* if it's called on another class than the one that declares it (`SetCollisionEnabled` on a `StaticMeshComponent`, from `PrimitiveComponent`).
  - Event, function: *Overrides* the parent's class, plus *First declared in* if that's a Blueprint overriding it too; else declared in this Blueprint.
  - Costs nothing: the decompiler knows it while it works (`BPNode.DeclaringClass`). Not stated: whether a module is the engine's or the game's (user: the name is enough).
  - Unknown for 11 of 7,907 calls in The Isle (client widgets missing from the server archives).
- **Flags**: a short readable list. The split (user, 2026-12-21):
  - functions, shown: Exec, Server/Client/Multicast (+Reliable, With Validation), Authority Only, Cosmetic, Static, Const, Private,
    Protected, Native, Editor Only. Hidden: Public, BlueprintCallable, BlueprintEvent, Event, HasDefaults, HasOutParms, Final, …
  - variables, shown: Replicated/RepNotify, Transient, Save Game, Config, Instance Editable, Read Only, Expose on Spawn, Private,
    Protected, Deprecated. Hidden: ZeroConstructor, IsPlainOldData, NoDestructor, …
- **Hover text** (toolbar, 8 to 32): text size of the hover card, for all graphs until FModel closes; not saved. Mouse wheel over it changes it by 1. A card that wouldn't fit the viewer gets a smaller text, not below the normal 11.
- **Verbose flags** toggle: every flag by engine name plus the hex value, also on pins. Off for each new viewer, not saved.
- **Struct members** (the small node between a struct and one of its values, Break in the editor): the input is called like the struct, as in the editor. It said "(unnamed)" until 2026-12-29.
- **Types** of C++ functions and variables name their struct, enum or class ("HitResult (Structure)"), and Vector, Rotator and Transform have the editor's colors. Outputs have the type the compiler gave them, where the function
  only declares a general one: the class picked for Get Component by Class, a table's row, the element of an array. Until 2026-12-29 the decompiler left out struct and enum names from the jmap.
- Editor metadata (Latent, Development Only, Call In Editor) isn't in cooked games, so it can't be shown.

### 5.5 Selecting and moving nodes
- Ctrl+drag selects in a box (Ctrl+Shift adds), Ctrl+click toggles, Ctrl+A all. Esc or Ctrl+click on empty space clears.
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
- A term in quotes has to be the whole name: `"Health"` doesn't find MaxHealth. "Find in Graph" in the member list (§5.11) uses that.
- Searches the opened graph only; it's repeated when another graph is picked. Searching all functions: `TODO.md`.
- FModel's window uses F3 for the JSON finder; it leaves the key to the viewer only while the viewer has focus.
- Code: `BlueprintGraphSearch` (index of names per graph, made on the first search; 97 ms for The Isle's largest graph, 13.7k nodes).

### 5.7 Copy to the Unreal Editor
- Menu **Copy Opened Graph**; **Copy Selected Nodes** (Ctrl+C). Writes the text the editor's own Ctrl+C produces, for the UE
  version FModel has set for the game. Same version to same version is the supported case (user); others may fail.
- Version differences. Samples from 4.27, 5.6 and 5.8 confirm both sides; the exact version each change starts in comes from engine history:

| From | Change |
|---|---|
| 5.0 | `real` pins with float/double subtype, single-precision flag; operators are `K2Node_PromotableOperator` (stores `OperationName` since 5.4); Construct Object's outer pin is `self` (was `Outer`) |
| 5.1 | `"/Script/CoreUObject.Class'…'"` paths and `ExportPath`. |
| 5.5 | `bDefaultsToPureFunc` (was `bIsPureFunc`); `UserDefinedStruct` in `/Script/CoreUObject` |
| 5.8 | casts carry `PureState` (before: `bIsPureCast`) |

- Operators in UE5 follow the editor's own rule (`FTypePromotion`): `Add_`, `Subtract_`, `Multiply_`, `Divide_` and the comparisons of any function library, on any type but text and DateTime, are `K2Node_PromotableOperator`. Graphs upgraded from UE4 keep the older nodes, which the cooked game doesn't show; the copied node does the same.
- Links are written on both pins and only between copied nodes. GUIDs are deterministic; the editor replaces them on paste.
- Nodes without a known format are skipped and counted, **never guessed**.
- **Only calls the editor takes are written as plain calls** since 2027-01-02. It drops a pasted call of a function that isn't BlueprintCallable or that only the compiler calls (BlueprintInternalUseOnly), with its wires and without a word
  (`UK2Node_CallFunction::CanPasteHere`); our message said all were copied. 367 of 2,274 graphs in The Isle and 276 of 1,506 in Sandfox had one. Now they're either the node they belong to or skipped and counted (`NodeWriter.IsPlaceable`): in The Isle only what the rules of state
  machines ask the animation ("time remaining"), as the numbers of its states mean nothing elsewhere.
  - **Parent calls** were the worst: of those, 137 could be pasted but called the Blueprint's own version, without end. They're `K2Node_CallParentFunction` now.
- Exported: calls (incl. array, parent-class and commutative math), variables get/set (incl. struct members), events, custom
  events, component-bound, key, Debug Key, axis, axis key, legacy Input Action and Enhanced Input events, function entry/result, Branch, Sequence, Switch (int, string,
  name, enum), Select (also over an enum), Equal and Not Equal (Enum), Byte to Enum, ForEach over an enum, casts, Make Struct/Array/Set/Map, Set Members in Struct, array Get, delegates (call, bind, unbind, clear),
  Spawn Actor, Add Component (both kinds), Construct Object, Create Widget, Timeline, Play Montage, AI Move To, async action nodes (Download Image, …), Async Load Asset /
  Class Asset, AI and ability task nodes, Create Event, interface messages, Create Drag & Drop Operation, Resolve and Make Soft Reference, Ease, Get Subsystem, Animation Started/Finished events, Play Animation with Finished event, Enum to String/Name, Format Text, Get Data Table Row, standard macros, DoOnce MultiInput. Confirmed with editor samples, except what `ENVIRONMENT.md` §4 lists under "Not in the samples".
- **Local variable and Assign** (`K2Node_TemporaryVariable`, `K2Node_AssignmentStatement`): belong to macros, but the editor lets them be pasted into any graph (sample 20). The variable's comment ("Loop Counter") is part of
  its name in the game, so it's written back too.
- Setting an array element is written as `K2Node_VariableSetRef` (format from sample 20; no game here has one, so not tried in the editor).
- Events and functions that implement an interface's name the interface as their parent; until 2026-12-29 they were copied as custom events.
- **Enum values are written by name**, as an enum pin takes nothing else: until 2026-12-29 the copied number pasted, but the Blueprint didn't compile ("'1' is not a valid enumerant"). A comparison of bytes is copied as Equal or Not Equal (Enum) if everything
  wired to it is of the same enum, else with its number. Two different enums stay a comparison of bytes; until 2026-12-30 they were copied as an enum node, which refuses the second one (sample 31).
- **Custom events keep their replication** (Run on Server, Multicast, Reliable, …) and access since 2026-12-30 (sample 33); before, the copy was an ordinary event, without a word. In 5.3 and later the number also has the flags every new event starts with.
- **Add Component with a template** is written as that node since 2027-01-02. As a plain call it pasted, but looked for a template that isn't in the new Blueprint and added nothing. The editor makes a new template with the class's defaults; the
  game's settings aren't part of the copied text, which the message after copying says. They're in the asset's JSON under the template's name (on the hover card).
- **Transform constants** are written as the editor does, location, rotation and scale (2027-01-02), angles to four decimals, as they come from a quaternion (90 would be 89.999992). Before, the editor refused them ("Invalid value for an FTransform"), and they were rounded to three decimals, on screen too.
- **Input events keep their settings**: key and modifiers, Consume Input, Execute when Paused, Override Parent Binding. Until 2026-12-29 "Ctrl E" was copied as a key of that name.
- Play Animation with Finished event has a node class per function: `K2Node_PlayAnimation` (confirmed by sample) and `…TimeRange`, both called "(legacy)" since 5.6, and `…2` of each since then. All four confirmed by samples.
- Ability tasks of the game's own C++ are recognised by their parent class, which only a jmap has; the engine's also without one.
- Skipped in Sandfox: 28 of the game's own async montage node, 2 events of a component. In The Isle: 70 calls that only make sense in a state machine, 29 casts whose class isn't loaded, 1 Task Wait Delay.

### 5.8 Results (2027-01-02)
- Editor samples v22: 607 of 629 nodes match in 4.27, 618 of 636 in 5.6; everything new since v13 matches, except ability tasks in 4.27, whose jmap doesn't have them, and one comparison that compiles like another node. 5.8 (groups 01-17): 264 of 276, the same misses as 5.6. Why the rest can't: `ENVIRONMENT.md` §4.
- The Isle, every Blueprint: 2,280 graphs of 485 Blueprints, 2,262 clean, 18 with warnings, **0 incomplete**, 0 failed, all rendered. 65,000 nodes and 70,453 links exported (69,589 on 2026-12-30, before replicated variables, soft references and pure nodes used several times became one node each). Sandfox: 1,512 graphs of 352 Blueprints, all clean.
- **Until 2026-12-29 the test covered only names with BP_, WBP_ and ABP_** (717 graphs), so "0 failed" said nothing about the rest: 11 graphs of gameplay abilities (GA_) and Ultra Dynamic Sky broke off partway. Fixed:
  - "Failed to find struct" (4 graphs): Blueprint structs were taken for C++ ones, by our own change of the same day (`6492aa8`).
  - A Blueprint function with an output called "ReturnValue" that isn't the last one: arguments were counted wrong (2).
  - SET by reference on a Select (5): only array elements were known as such a target.
- Also fixed then: the text for the editor was broken if two nodes bound the same event, and a **binding to another object's function** was shown as this Blueprint's own. It's a Create Event node with that object now, as in the editor.
- Without a jmap: §5.12.

### 5.9 Known decompiler gaps
The graphs in The Isle that still have warnings are all complete. Among BP_, WBP_ and ABP_ Blueprints it's 10 (30 before the v7 samples):

| Cause | Graphs |
|---|---|
| Client widgets, missing from the server archives: `BP_PlayerController` (Event Graph, SetupAdminPanelList, UpdateTeamJoinRequest, UpdateTeamMembers), `BP_TestHuman` (Create-, Kill-, ToggleLootingScreen), `BP_SpectatorName`, `BP_ReplayPlayerController`, `BP_ItemDragGeneric`. Should be fine with the client's archives. | 10 |

- 3 more warned about missing C++ members until 2026-12-28 (`BP_Ptero_Harass_MeatChunk`, `BP_TestHuman` twice). The jmap was older than the archives; one of the same build has them. **So for "not found" in `/Script/…`, check the jmap's age first.**
- **Members of a class that isn't loaded** never stop a graph:
  - Functions: inferred pins (outputs with name and type, inputs as "Param 1"). One warning per function, not per call.
  - Variables: name, and the type of what they're connected to (function parameter, Branch, Set, float conversion); otherwise unknown and gray. The hover card says "(from the connection)". One warning lists them all.
- **Macros of the game** can't be put back: their names aren't in cooked games, and there's no end of them (user). Their content is shown as ordinary nodes, "Local Boolean" and Assign included, without a warning, because
  the same nodes can also have been placed by hand. In The Isle: `BP_HallucinationFog` and `BP_BurrowBase` (3 times), probably "random item of an array, and whether there was one".
  - The same each time: Branch on `Length > 0`, which sets a Local Boolean to true or false, then `Array[RandomIntegerInRange(0, LastIndex)]`. Not Flip Flop (user's question, sample 35): that turns its variable around with one NOT and is found already
    (5 in The Isle). The engine has a function for a random item (`Array_Random`), but no macro of this shape that we know of; its macros are assets, which aren't in the source, so only the editor's right-click menu can tell for sure.
  - Sandfox's `SFHaris` has another one: a Local Boolean that is only ever set to true and then leads the other way, like a Do Once with a second output.
  - **Placed or the compiler's?** The compiler makes such variables too, and those are folded away: read by a Select, or passed by reference right after being set (or never set). That covers all 304 in The Isle; every
    other reader means a real node. Variables that aren't connected to anything still give a warning, as something wasn't understood then.
  - A by-ref SET on a plain variable, and an Assign to one, compile to the same as SET and are shown as that.

### 5.10 Code
`FModel/Viewers/BlueprintGraph` (no WPF): `BlueprintDecompiler` (open, decompile, isolation, problems), `BlueprintGraphScene`,
`BlueprintGraphColors`, `BlueprintGraphTooltips`, `BlueprintGraphFlags`, `BlueprintGraphSearch`, `BlueprintClipboardExporter`. UI:
`BlueprintGraphViewerView` + `BlueprintGraphViewerViewModel`. Entry point: `CUE4ParseViewModel.ShowBlueprintGraph`.

### 5.11 Member list
What the Blueprint itself adds and changes, in the table viewer's popup (§9: same cells, copy, details, Go To). The list button in the graph's toolbar opens it over the graph, also when
the graph itself fails (no jmap, bytecode off). **"Show Blueprint Graph" on a Blueprint without any graph shows the list over its JSON instead**, with "has no graph" in its title and a line in the log (263 of 282 in Wild Omission, 418 of 736 in The Isle).

- **Own Properties:** name, type, default, flags (short list, §5.4). In widget Blueprints that includes the widgets marked "Is Variable"; the whole tree is in the preview (§11).
- **Own Components:** as a tree, with class, what they're attached to, and the values changed on them.
- **Changed Inherited:** values that differ from the parent's, with the class that declares each one; for the parent's components what's changed inside. Many Blueprints have only these.
  - **Parent's Value** (user, 2026-12-29): from the nearest parent Blueprint that stores one, else the C++ default (only with a jmap, else "(C++ default)"). For a component: what the parents have for the members changed
    here; those only C++ sets aren't listed.
  - Known for 21,689 of 23,033 values in The Isle, and different from the own one in all but 33 (references that show as None on both sides). The rest are components whose changed members only C++ sets.
  - **Values are whole** since 2026-12-30. A class stores only what differs from its parent, also inside structs, sets and maps: `ABP_Carnotaurus` removes one of seven entries from a set, which is stored as an empty set plus the
    entry to remove, and was shown as empty. Now the classes' parts are put together (`StoredDifference`), down to the C++ default. Without a jmap that one isn't known: "(C++ default) + (…)".
    Some read the same as the parent's (135 in Sandfox): the class stores them, but without anything that differs.
- **Generated:** what the compiler adds (animation nodes, `UberGraphFrame`), only if there is some. With the class's *Sparse Class Data* since 2026-12-30: values all its objects share, in animation Blueprints the nodes' settings.
- **Show all** (off by default, not saved) adds what's inherited to the first two lists, fainter and after the own ones, with a *Declared In* column. The lists are then called All Properties / All Components.
  - Components made by C++ are named as in the editor: "HealthComponent (SCHealth)", variable and object. *Changed Values* is only what this Blueprint changes.
  - Defaults come from the nearest class that stores one. If no Blueprint does, it's the C++ default, which is only in a jmap: with a usmap the cell says "(C++ default)". The same for
    texts, soft and weak references, which a jmap leaves out. The jmap's values are from the running game, so what it changed after starting (e.g. from config files) is in them.
  - C++ properties come from the mappings file, usmap or jmap, so also those Blueprints can't see. No flags, and only "Object Reference" for objects, as a usmap doesn't have more.
- **Root component:** its name is light orange in every list (user). `RootComponent` is only a second pointer to it that every actor has, so its value is just that component's name.
  - Made by C++: the object `RootComponent` points to. Else the first scene component of the topmost Blueprint (`USimpleConstructionScript::ExecuteScriptOnActor`).
  - Unmarked if C++ made scene components but set none as root: the engine then picks one "arbitrarily" (6 Blueprints in The Isle and Sandfox).
- Filter (Ctrl+F) over all columns, sorting by header. **Find in Graph** in the right-click menu outlines the member's nodes in the opened graph and goes to the first; it says so if there are none.
- Found nodes and hover cards stay left of the popup.

How it's told apart, checked in three games (1,172 Blueprints, `ENVIRONMENT.md` §4):
- A component's variable has the name of its node in the construction script; every node has one.
- The user's variables are `BlueprintVisible` or `BlueprintAssignable`, the compiler's are neither.
- **A default that isn't stored is zero, false, None or empty.** The engine compares a class's own variables with zero when it saves the defaults, and always stores structs
  (`UScriptStruct::CompareScriptStruct`; true for all 2,805 struct variables).
- **Components made by C++ are objects inside the class's default object**, also unchanged ones. Compared with the jmaps' C++ default objects: 3,271 of 3,274 found (the 3: an AI controller's `ActionsComp`).
- Compared with the jmaps: the root is right for all 777 Blueprints whose root is made by C++, and so are all 89,394 C++ defaults that are plain values.
- Not in cooked games: categories, tooltips. Before UE 4.25 variables can't be listed, and the popup says so.

Read in the background when first opened: 0.2-0.9 ms typically, 0.9 s for the largest (1,692 components). "Show all" is read when first ticked: 0.1-0.2 ms typically, 0.15 s at most. The jmap is gone through once per session (0.1-0.3 s for 120 MB), in the background: the list shows first, the values follow. Only where each default object is stays in memory (1 MB). The rows only point at the parsed class. One unreadable object costs its own row and is logged. A value CUE4Parse can't read says "(can't be read: MapProperty)", here and in tables (2026-12-30; before, the cell was empty).
Code: `Viewers/Tables/BlueprintMembers` and `CppDefaults` (the jmap; both no WPF), `BlueprintMembersViewModel`.

### 5.12 Without a .jmap
Any other mappings do: a `.usmap`, or the ones FModel downloads. They have the members of C++ classes and structs with their types, and enums, but **no functions, no flags, and no classes for objects in C++ variables**.
The toolbar then says "no .jmap", with a tooltip on what that costs.

| The Isle, 717 graphs | with jmap | with the user's usmap |
|---|---|---|
| Come through to the end | 717 | 717 (551 before) |
| Nodes, macros | 31,376 | 31,374, all macros the same |
| Different graphs with exactly the same nodes | | 527 of 598; the rest mostly differ in a missing class name in a title |

Sandfox (4.27) and Wild Omission (5.3), with their jmaps cut down to what a usmap has: 271 of 283 and 30 of 30 graphs the same. Editor samples v12: 313, 314 and 258 nodes match (with jmap 320, 319, 263).

**Without any mappings** too, for UE4 games that work without: Road Nations and Lotto 6/49 (4.26), 42 graphs, all through to the end, 38 with the same nodes as with a jmap (that of another game, 4.27). Before 2026-12-29
15 of them stopped halfway at a constant of a C++ struct ("Value cannot be null"); now its values show without names. The toolbar's warning is the same.

- **Inputs of C++ functions** are "Param 1", "Param 2", with the type of what's connected. UE5 gives some names away: a float that's converted goes through `CallFunc_Delay_Duration_ImplicitCast`. Outputs always have their names.
- **Pure or impure**, in this order:
  1. The bytecode. Nobody reads the output: impure, as the compiler leaves out unused pure nodes. Written in several places, or the call is another one's argument: pure, as the compiler repeats those.
  2. The engine's most used classes: a list of exceptions made from the jmaps' flags of 4.27, 5.3, 5.6 and 5.8 (`Engine/KnownFunctions.cs` in UEBlueprintGraphViewer).
  3. The name: pure unless it starts with something to do ("Set", "Spawn", "Create", …). **The hover card then says "going by its name".**
  - Right for 99% of 9,696 calls in three games. Wrong mostly for getters the game made callable, like `IsDevOrAdmin`.
- **Macros and nodes made of several calls** need the parameter names of 19 engine functions; those are in the same file and were checked against the jmaps of all four versions.
- **Struct constants** whose members can't be told apart (some are transient, which only a jmap says) show their values without names: 9 graphs in The Isle. They're left out when copying.
- **Full paths of C++ types** (needed for copying) come from the game's own list of script objects in `global.utoc`. Games with `.pak` files only don't have one: there only the basic types (Vector, …) have a path.
- **Copying to the editor** works, but wires to "Param 1" have to be connected again; the message says so.
- The widget preview still needs a jmap: the default values it's made of are only there.
- Code: `JmapData` has a second constructor for other mappings (`HasFunctions` is false then), chosen by `BlueprintDecompiler.GetClassData`.

### 5.13 Go to Definition
**Double-click a node**, or **Go to Definition** in its menu, as in the editor:

| Node | Leads to |
|---|---|
| Call of this Blueprint's function or custom event | that graph, centered on its first node, which is selected |
| Call of another Blueprint's, also one inherited from a parent | the same in a new tab, or in the tab that already shows that Blueprint |
| Bind Event, Unbind, Create Event | the event or function that's bound |
| Event or function that overrides a parent Blueprint's, or a "Parent:" call of it | the parent's |
| Variable with RepNotify | its OnRep function |
| Function of a Blueprint interface | the Blueprint that implements it; if there are several, a list to pick from |
| Event or function that implements an interface's | the list of other Blueprints that implement it |
| C++ function (also of a C++ interface), class that isn't in the archives, 25 tabs open | nowhere; a line at the bottom of the graph says why, for 5 seconds |

- The hover card says where a double-click leads ("Double-click: go to Fire").
- **Back** (toolbar arrow, Alt+Left, the mouse's back button) returns to the graph, position and zoom from before, also in another tab; up to 50 steps, until the tab is closed. Without steps, or without the focus in the graph, those keys
  go to FModel's explorer as before.
- Double-click on empty space still fits the view. Nothing is saved.
- **Interfaces:** every Blueprint that implements one imports it, so only the interface's referencers (`PackageRefIndex`, §4) are read: 1 to 27 in The Isle, 81 ms at most outside FModel. It stops after 10 seconds and says how many weren't checked.
  - Listed are those with the function itself. Not: child Blueprints that only inherit it from a parent, and which one a call reaches at runtime.
  - Games with .pak files only have no such index, and C++ interfaces aren't in it: a message says so. Reading every package instead takes 10-33 s.
  - The hover card of such an event says "Implements:" instead of "Declared in: this Blueprint".
- Checked for every node of both games: The Isle 3,065 definitions in Blueprints, all found; 24,069 in C++, 74 of missing classes, and 277 nodes that lead to interfaces (147 with one Blueprint, 104 with several, 26 with none, mostly editor-only ones). Sandfox 917 found, 1 not: the game binds an event that it doesn't have.
- Code: `BlueprintNavigation` (what a node leads to, no WPF), `BlueprintGraphViewerViewModel` (history, tabs, messages).

## 6. Checks before calling something done
- Unit tests and CI pass; only SkiaSharp 2.88.9 is resolved.
- Tables and member list: `bp-tests.sh tables` ends with "all passed".
- BP graph: samples don't score lower (4.27 607/629, 5.6 618/636, 5.8 264/276); `bp-tests.sh` ends with "all passed" for all five games, with no fewer clean graphs; macro counts don't drop.
- Ref-graph: `bp-tests.sh refs` ends with "all passed"; depth 1 Referencers equals "Find References" without second copies; no `.uasset` reads while building.
- UI changes are tried in FModel itself (Wine, `ENVIRONMENT.md` §5).

## 7. Decisions
- 2026-11-19: SkiaSharp.Views.WPF 2.88.9. Viewers open under the JSON, with "Open in Separate Tab". Order: curves, ref-graph, BP graph.
- 2026-11-19: Ref-graph = hard imports between all IoStore packages, from container headers. `/Script` and soft references deferred.
- 2026-11-19: Classes resolved in the background, warning above 500 header reads.
- 2026-11-19: Work is pushed directly to the Civ01 forks.
- 2026-11-23: Ref-graph traversal is directional per side.
- 2026-11-24: Own layouts instead of MSAGL (user reported a hang at 100+ refs, depth 2+).
- 2026-12-01: Radial spread as a toggle, not automatic.
- 2026-12-16: Circular ships with Direct only; Full chain on the backburner (done 2026-12-28).
- 2026-12-17: BP graph reuses UEBlueprintGraphViewer's core with our own view. jmap required, from the existing mappings setting.
- 2026-12-18: Decompiling never crashes FModel; UE editor colors; pure ≠ impure (user).
- 2026-12-18: Copy whole graph and selection in the format of the game's own UE version (user).
- 2026-12-18: Menu item enabled only for Blueprint classes in the explorer (user).
- 2026-12-21: Flags: short list + Verbose toggle, off by default and not saved, to keep FModel's settings clean (user).
- 2026-12-21: Dragging nodes, positions not saved; Shift-drag kept as a proposal (user).
- 2026-12-25: BP graph search in the opened graph first; "all functions" later. Table viewer as in §9 (user agreed to start once samples covered it).
- 2026-12-25: Table viewer (user): right-click is the menu only; left click copies the cell; no free-form text selection, for performance; whole row
  as the editor's CSV; popup first, a side panel only if it turns out badly; internal names of Blueprint enum entries on hover.
- 2026-12-25: Struct/enum layout as an overlay in the bottom right corner of the JSON, not a split view; one shared view for both (user).
- 2026-12-26: Widget preview (user asked for a rough one, with the packed Slate images or ImGui). Slate's layout rules and Skia, not ImGui: ImGui has none of
  Slate's panels, brushes or fonts, and only runs inside the OpenGL window. Game screenshots are used for comparison instead of designer ones (user).
- 2026-12-26: Ref-graph Type filter (user's proposal: hide or dim the rest). Dimmed, so that the way to a match stays readable; hiding with a new layout is an option.
- 2026-12-26: Ref-graph hover card with path and container, after a delay (user's proposal).
- 2026-12-26: Ref-graph export (user): same as FModel first, then full chain, then strict. Export Raw and Convert directly in the menu with the variants one level below (user, after trying two levels). Strict was planned last because
  it seemed to need a CUE4Parse change; it didn't. FModel's queue, not one asset at a time (5-20 times slower, §12).
- 2026-12-27: Member list and owner on hover (user). A popup reusing the table viewer's, not a sidebar; changed inherited values as a list of their own; module names without telling engine from game.
- 2026-12-27: Member list after the user's test: "Own Properties" / "Own Components", a "Show all" checkbox with inherited ones faint, resizable popup that scrolls sideways.
- 2026-12-27: Member list: root component in light orange, `RootComponent` names it instead of repeating its values, C++ defaults from the jmap (user).
- 2026-12-29: BP graph also without a jmap (user). Pure or impure may come from the function's name then, as long as the hover card says so.
- 2026-12-29: "Native" and "Static" on the hover card stay as they are; "Open Copy From" for assets in several archives goes to the backburner (user).
- 2026-12-29: Ref-graph "Hide filtered" next to Type (user's name for it). Wider layout for big event graphs to the backburner (user).
- 2026-12-29: Widget preview gets more screen sizes and the first frame of animations; list entries and materials stay on the backburner (user). The last frame came along: it's the same code, and an animation that
  fades something in has nothing to see in its first.
- 2026-12-29: Go to Definition by double-click, as in the editor, with Back and Alt+Left; into other Blueprints in a new tab (user).
- 2026-12-29: Go to Definition for interfaces: straight to the only Blueprint, a list if there are several (user).
- 2026-12-29: The decompiler's tests fail on lost content, not only on exceptions, and run on all five games (user, after `SFPlayerControllerBP`). A list of simple rules (`BlueprintGraphChecks`), no stored graphs to compare with.
- 2026-12-30: The tests of the ref-graph, the curve viewer and the tables were reviewed for blind spots like the decompiler's (user). Same approach: a few general rules and a check of whole games.
- 2026-12-28: Curve fixes have to hold for UE4 as well (user: at least 4.23 and 4.27) before they're offered upstream. The boundary rule from 5.8 was removed.
- 2026-12-28: Text size of the BP graph's hover card as a box in the toolbar, kept until FModel closes (user).
- 2026-12-28: Unknown variables no longer stop a graph, Circular gets Full chain (user). Widget curtain rule: left as a known gap until a real widget has the problem, since it could only be tested on a made-up one (user).
- 2026-12-28: Find References lists every copy of an asset again, as vanilla does: which archive to edit matters to modders (user). In the ref-graph they're one marked node.
- 2026-12-28: No patterns for a game's own macros; Local variable and Assign are ordinary nodes, shown and copied (user, sample 20).
- 2026-12-28: Moving the reference index out of CUE4Parse waits until FModel `dev` moves to a newer CUE4Parse; the approach is looked at again then (user, `ref-index-migration.md`).
- 2026-12-28: Ref-graph for pak games is dropped, not deferred: it would have to read every asset (user).
- 2026-12-28: CUE4Parse stays at the version FModel `dev` uses (user). Its newer `master` was merged and taken back.
- 2026-12-28: Our code moved out of upstream's files where that changes nothing: the compiled code before and after is the same, member by member. Menus and commands stay, slimming them would
  mean rewriting (user). The splitter height isn't saved any more: no settings for now (user).
- 2026-12-27: Side panel can be hidden with Ctrl+` (§13). Shortcut only, no button, so that upstream's files stay nearly as they are (user).
- 2026-12-22: 5.8 samples kept as a regression check; new samples only for 4.27 and 5.6, since 5.8 adds nothing but `PureState`.
- 2026-12-22: Nodes the compiler splits up are put back in code (not JSON patterns), from the engine source plus v7 samples.
- 2026-12-22: `feature/bp-graph` replaces the two older branches (user). This spec moved into the repo.

## 8. Backburner
Moved to `specs/TODO.md` (2026-12-30), with everything else that's open.

## 9. String table and data table viewer
Opens by itself under the JSON of a `UStringTable` or `UDataTable` (composite tables included), like the curve viewer. A string table is Key +
Source String; a data table is Row Name (stays in place when scrolling) + one column per member of its row struct. Blueprint structs' members
lose their `_12_<guid>` suffix.

- **Cells:** primitives, names, texts, enums and flat engine structs (Vector, Color, …) as text.
  - References (object, class, soft): the path, with a blue circle in front that opens the asset with FModel's own navigation. Grey: engine
    class or not in the loaded archives. The class is in the tooltip.
  - Structs, arrays, sets, maps: a cyan bar in front that opens the details popup.
  - Blueprint enums: the name typed in the editor; the internal name (`NewEnumerator1`) on hover.
- **Left click** on the text copies the cell as shown, so does Ctrl+C. **Right click:** Go To (or Go To Row for a row handle: opens its table at that row,
  or scrolls there if it's the same one), Show Details, Preview, Copy, Copy Row as CSV. Only what applies is listed; Copy always is.
- **Copy Row as CSV** gives the row's line as in the editor's own CSV export of the game's UE version, without the header line.
- **Details popup** lies over the table on the side away from the clicked cell. Deeper values open in the same popup: back arrow or Backspace, clickable
  path, Esc closes. It has the same cells, clicks and menu as the table.
  - **Size** (user, 2026-12-27; also for the layout and member popups): drag the free edges or the corner, double-click them for the automatic size. Kept for the next ones until FModel is closed, not saved.
  - Columns are as wide as their text, up to 260 px; what's left goes to the one with the most text cut off. If they don't fit, the grid scrolls sideways (bar or Shift+wheel).
- **Preview** of textures and sounds in the same popup. Texture: wheel zooms, drag moves, double-click fits; decoded at 2048 px at most. Sound: length and
  channels; Play hands it to FModel's audio player. Soft references don't say their class, so those are tried, and the popup says if there's no preview.
- **Sorting:** header click ascending, again descending, third time the table's own order. Numbers as numbers, `Row_2` before `Row_10`. **Filter** (Ctrl+F):
  row name or any cell's text. Both run in the background.
- **Errors** show in the cell, popup or toolbar and go to the log. If the table can't be built at all, only the JSON shows, and the log says why.
- **A table cut short says so** (2026-12-30), in the toolbar and the log: "only 39 rows could be read, then: Missing prop mappings for type ItemStat". With outdated mappings CUE4Parse stops at the first row it can't read, and
  the table looked complete. The same for structs and enums (`UObject.ReadError` in our CUE4Parse).
- **Static arrays inside structs** are written like the editor does, one member per element: `A[0]=7,A[1]=8`.

**Memory.** The table only points at the already parsed asset: a cell's text is made when it comes into view and not kept (huge structs: just the start).
Only rows on screen have controls, for all columns up to 40 of them; in wider tables only for the columns on screen. (Measured
2026-12-25, 27 columns, Wine: a sideways scroll step takes 1-2 ms instead of 17-37 ms, a vertical one 4-9 ms instead of 3-9 ms; opening costs about 0.3 s more there.) At most one previewed asset per table, dropped when its page closes. Checked 2026-12-25 under Wine: 80 table
openings and 65 texture previews in a row, memory went up and back down each time.

**Code:** `FModel/Viewers/Tables` (no WPF, tested): `TableFormat` (editor CSV text and cell text), `TableModel` (rows, columns, details, sort, filter).
WPF: `TableGrid` (the grid with its clicks and menu, used by table and popup), `TablePopup`, `TableViewerView`, `ZoomableImage`; view models
`TableHostViewModel` (copy, Go To, popup; base of table and layout), `TableViewerViewModel`, `TablePreviewPage`.
- `TableGrid` sets the stretched column's width itself. With a star width WPF squeezes the other columns instead of scrolling.
- `TableGrid` has a 2 px row header on purpose: WPF nearly hangs (thousands of layout passes) when it scrolls to a cell in a frozen column while the
  grid is scrolled by a fraction of a pixel, and the row header avoids that.

**Test data:** samples v12 (4.27, 5.6) and The Isle, see `ENVIRONMENT.md` §4. All 1,792 cells of `DT_With_Struct` equal the editor's CSV in both versions.
Known: cooked texts have lost their `[…]` package namespace, so `NSLOCTEXT` in a copied row has an empty one.

## 10. Struct and enum layout
Opening a Blueprint struct (`UUserDefinedStruct`) or enum (`UUserDefinedEnum`) shows its layout over the bottom right corner of the JSON. It's the table
viewer's popup (§9) by itself: same cells, copy, menu, back arrow. × or Esc closes it; the tab menu's "Show Layout" brings it back.

- **Struct:** name, type in the editor's words ("Map of String to Integer", "Actor Object Reference"), default value. Before 4.25 the types aren't read.
- **Enum:** name typed in the editor, value, internal name. The compiler's own `…_MAX` entry is left out, as in the editor.
- **Types that are Blueprint structs or enums** have the cyan bar: their layout opens in the same overlay and is only loaded then. Go To opens the asset.
- C++ structs and enums aren't assets, so there's nothing to open for them.
- Code: `TypeLayout` (makes the `TableModel`), `TypeLayoutViewModel`; `ViewerViewModel.IsOverlay` makes `ViewerSplitPanel` lay a viewer over the document.

## 11. Widget Blueprint preview
"Show Widget Preview" (explorer, search, tab menu) shows a widget Blueprint under its JSON the way the game first lays it out, on a 1920 × 1080 screen or another. In the
explorer only enabled for widget Blueprints. Needs a `.jmap` as the mappings file.

### What it does
- **Properties:** cooked widgets store only what differs from the engine's defaults, and those are in the jmap (`UMG.Default__Button` …). Order: engine default,
  each Blueprint class on the way down, the widget's own; structs merge member by member.
- **Layout** follows `ComputeDesiredSize` / `OnArrangeChildren` of Slate: canvas, boxes, overlay, grids, wrap, scroll, size, scale and switcher panels, render transforms,
  the project's UI scale rule and curve (`DefaultEngine.ini`, else the engine's). A rule in the game's own code (Custom) isn't known and counts as "shortest side". Nested widget Blueprints and named slots are filled in.
- **Drawing:** brushes (image, 9-slice box, border, rounded box, tiling, tint), textures, sprites, the engine's own packed images (`Engine/Content/Slate`, png and svg),
  the game's fonts with outline and shadow, wrapping, rich text styles, progress bars, sliders, check boxes. A material shows its main texture and color only.
- **Hover:** name, class, which nested Blueprint it's in, slot settings, size, text, font, image, and why something looks different from the game.
- **Double-click** on a nested widget Blueprint opens it with its own preview; the menu has Go To for each Blueprint around the widget and its image, copy of name, class and text.
- **Toolbar** (nothing is saved): Outlines; Hidden widgets (those a script or animation shows later, also fully transparent ones; on a full screen, one that covers everything or
  lies over texts and controls, like a fade or loading screen, is drawn at 25% so the rest stays visible, and hover prefers what's under it); Full screen, on by itself if the root canvas depends on its size, else the
  widget has the size it asks for. Export as PNG at real size with a transparent background.
- **Screen:** 1024 × 768, 1280 × 720, 1280 × 800, 1920 × 1080 (at first), 2560 × 1440, 3440 × 1440, 3840 × 2160, and a phone both ways. The game's UI scale for that size is applied, so a widget of its own size changes
  too. Sandfox: scale 2 at 1080p and 720p, 3 at 1440p, 4 at 2160p.
- **Animation** (only there if the Blueprint has or inherits some): shows the widgets as they are in its **first or last frame**. An animation that fades in has nothing to see in its first; the banner then names what's fully
  transparent, and also what is hidden until a script shows it (Hidden widgets shows that), and what can't be shown.
  - Taken from the animation's own tracks: opacity, render transform, colors, visibility, slot offsets, and other numbers, vectors and checkboxes. A channel without keys leaves the widget's own value. Hover lists the animated properties.
  - Not: material parameters (named in the banner), values added on top of others (Additive, Relative), events and sounds (nothing to see), animations of nested Blueprints (open those).
  - What a script or another animation did before isn't known: only this animation's own properties change. What it animates is never taken for a curtain.
  - A track whose widget the game's makers have deleted since is named in the banner; the game skips it too.
- **Curtains:** on a full screen, an opaque plain color that covers everything, with texts or controls under it and none above, is left out, as the game's UI can't stay like
  that. The banner names it; with Hidden widgets it's drawn at 25%. Images over the whole screen (glass, scan lines) are drawn, but hovering looks through them.
- Errors and missing images or fonts show in a banner and in FModel's log pane: name, reason, the widgets that use it, and archives that aren't loaded (10 lines at
  most, everything in the log file; each once per viewer). It doesn't matter which chunk an asset is in, as long as its archive is loaded. Loading runs on its own thread with a large stack and a 60 s limit (`BlueprintDecompiler.Isolated`).

### What can't match
Scripts and C++ don't run, so these are missing or show their placeholder: lists and inventories filled at runtime, texts set by code, key icons by input device, selected and
hovered looks, materials' effects, the game behind the UI. Widgets drawn by the game's own C++ code get a dashed box with their class name.
Guesses, each said on hover: a nested Blueprint's own "…Text" property goes into its placeholder text; of several texts on top of each other only the topmost shows.

### Results (2026-12-26)
Compared by eye with the user's game screenshots. Everything not listed under "What can't match" sits where it does in the game.

| Game | Widget Blueprints | Failed | Not shown | Slowest |
|---|---|---|---|---|
| The Siege and the Sandfox (4.27) | 87 (5,170 widgets) | 0 | 0 | 0.6 s, frame 56 ms |
| Wild Omission (5.3) | 61 (4,706 widgets) | 0 | 1 (map drawn at runtime) | 0.3 s, frame 6 ms |

The Isle's `WBP_Title` came out black (user, 2026-12-26): its `FullscreenFade` is a black image over everything, visible by default, that the script hides and the quit
animation uses. Led to the curtain rule above; checked by rebuilding the widget from the JSON the user sent.
Animations (2026-12-29): all 94 in 44 of Sandfox's Blueprints at both ends, no failures; 11 have tracks for widgets that no longer exist, and there was no other kind of track it can't show. The other two games have none.
The user's 5.6 sample (v14) fades a button out: first and last frame are right. In UE5 tracks for double and enum values are from the engine source only. Road Nations (4.26, no jmap of its own): 3 Blueprints with 21 widgets, no failures. Lotto 6/49 (4.26) has no widgets.
Known difference: Sandfox's navigation map is yellow/green instead of its region colors, which a script gives the material.
Memory: replacing the preview of that map ten times stays level.

### Code
`FModel/Viewers/Widgets`: `WidgetDefaults` (jmap) → `WidgetTreeLoader` (tree of `WidgetNode`) → `WidgetAnimation` (values of one frame) → `WidgetLayout` → `WidgetPainter`, with images and fonts from `WidgetResources`;
`WidgetPreview` ties them together, `WidgetScene` shows a recording of the result (`SKPicture`), `WidgetDescription` writes the hover text.

## 12. Ref-graph: select and export
Select nodes in the ref-graph and add their assets to FModel's own export queue (Views → Export Session), which does the exporting, progress, cancel and list of failures.

| Step | What | State |
|---|---|---|
| 1 | Selection; Export Raw ▸ Selected; Convert ▸ Selected + Materials and Textures | Done 2026-12-26, tried by user |
| 2 | Full Chain for both, with a question when it's large | Done 2026-12-26 |
| 3 | Convert ▸ Selected Only (strict) | Done 2026-12-27 |

### Selecting
- As in the BP graph (§5.5): Ctrl+drag a box, Ctrl+Shift+drag adds, Ctrl+click toggles a node, Ctrl+A all. Esc or Ctrl+click on empty space clears (user, 2026-12-27;
  not with Shift, which only ever adds). Left-drag still pans. Same outline as there.
- **With a Type filter** the box and Ctrl+A take only matching nodes (pick Texture2D, Ctrl+A: every texture in the graph). Ctrl+click takes any node. While classes are still being
  read, only the ones known so far match.
- "12 selected" shows over the graph's top right corner, not in the toolbar: there it can wrap the row, which moves the graph under the pointer. Only drawn nodes can be selected.
- After a new depth, direction, Expand or re-root, nodes that are still drawn stay selected (by package ID). Changing the filter leaves the selection alone. It isn't saved.
- Esc stops FModel's work first if there is some, and clears the selection only otherwise (both graphs).

### Menu
Right-click on a selected node acts on the whole selection ("Selected (12)"), on another node only on that one ("This Asset"; the selection stays), on empty space on the selection.

- **Export Raw ▸** Selected (12) · Selected + Full Chain (340)
- **Convert ▸** Selected Only (12) · Selected + Materials and Textures (12) · Selected + Full Chain (340)
- **Copy Paths (12)** (also Ctrl+C), one per line. Empty space also has Select All and Clear Selection.

Export Raw has no strict variant because it never adds anything.

### What gets queued
- **Export Raw:** the package's files as they are (`RawDataExporter`). Exactly the selection.
- **Convert:** the package's main asset, found like the node's class (§4, Node colors), if it's a texture, sprite, flipbook, static or skeletal mesh, geometry collection, groom,
  animation or material. A skeleton only if FModel's "Treat Skeletons as Empty Meshes" is on, as in FModel's own menu. Anything else is counted as "nothing to convert".
- **FModel's exporters add some assets while they run**, as with any export in FModel. *Selected Only* leaves these out:

| Selected | Also exported |
|---|---|
| Texture, animation | nothing |
| Mesh | its materials and their textures, unless "Auto-Export Attached Materials" is off (on by default); a skeletal mesh's DNA file always |
| Material | its textures, always |

- Format, quality and folders are FModel's settings. If "Export Immediately" is on, the export starts right after queueing, as with FModel's menus. No new settings.
- Not included: JSON, audio and code (FModel writes them straight to disk, audio also needs the open tab); levels and Blueprints as scenes (one level can add hundreds of assets).

### How it works
- FModel's `CUE4ParseViewModel.Extract` can't be used: it resets the current tab for every asset, which would close the graph. `ViewModels/Viewers/AssetQueue` loads each
  package and calls the public `ExportSessionViewModel.Instance.Session.Add` instead. It opens no tab and shows no JSON.
- **No upstream file changes**, neither in FModel nor in CUE4Parse. `RefGraphScene` implements `ISelectableScene`, `SelectionStyle` (Core) draws box and outline for both graphs, `QueueSummary` words the log line.
- What an upstream merge can break: `ExportSession.Add`, `RawDataExporter`, `ExportSessionViewModel` (`Session`, `IsRunning`, `ExportAutomaticallyAsync`). A rename shows as a compile error in
  `AssetQueue` only.
- Runs on FModel's worker (`ThreadWorkerView.Begin`), with the progress in the status bar ("Queueing 861 of 8,279 assets"), so Esc stops it; what's queued by then stays queued. FModel refuses it while it's busy, as for its own menus.

### Errors
- An asset that can't be read is skipped and logged with its reason, 10 at most in the log pane, all in the log file. The rest carries on.
- One summary line: "Queued 42 of 60 assets for export: 15 have nothing to convert, 2 are already queued, 1 failed". For a full chain also how many assets in it aren't in the loaded archives; the pop-up says that too.
- **Already queued:** the queue knows an asset by its path only, so raw and converted of the same asset can't be in it together; the second is refused silently. Told by `TotalQueued` not
  growing, and counted. No queue of our own needed.
- **While an export runs**, nothing is added and the log says so: the queue is emptied when the export ends, so late additions could get lost.
- Failures during the export itself show in the Export Session window, as always.

### Full chain
- Follows dependencies only, from all selected assets, down to the last one, past the drawn depth and the 2,000-node limit. Each asset once, so circular references end by themselves.
- Hard references only (what `PackageRefIndex` knows); assets loaded through soft references are missing. Engine assets are included.
- The menu shows the count, made in the background when it opens. Counting reads no files: 4 ms for The Isle's largest Blueprint chain (8,459 assets), 10 ms for a whole small game.
- **Above 1,000 assets a pop-up asks first**, before anything is loaded: the total, how many per level (five, then "deeper"), with several selected also the longest chain among
  them, and [Export all] [Only down to level N (361)] [Cancel]. N is the deepest level that stays within 1,000, at least 1; the button is missing if that would be everything.
- The limit is fixed, no setting, and the same for raw and Convert. No size on disk: what's known up front can leave out separately stored texture and mesh data.
- The longest chain takes a walk per selected asset, so that search stops after 0.3 s (those with the most imports are tried first).
- Code: `DependencyChain` (no WPF, tested: walk, levels, suggested level, the pop-up's text); the pop-up is FModel's own message box, from `RefGraphViewerViewModel`.

Memory for Convert, which loads everything before exporting (outside FModel, all chains exported at once):

| | Assets | Converted | Queueing | Held until exported |
|---|---|---|---|---|
| The Isle `BP_Tyrannosaurus` | 8,459 | 1,679 | 5.5 s | 219 MB |
| Wild Omission, whole game | 4,812 | 3,739 | 5.4 s | 189 MB, freed after the export (7.6 s, peak 1.3 GB for the process) |

Chain sizes, up to 300 random assets per name prefix (typical / largest), measured 2026-12-26:

| | Wild Omission | The Isle |
|---|---|---|
| `T_` | 1 / 1 | 1 / 1 |
| `SM_` | 10 / 30 | 37 / 102 |
| `MI_` | - | 34 / 266 |
| `BP_` | 21 / 841 | 118 / 8,459 (1 in 10 has about 6,800 or more) |

### Selected only (strict)
- Exactly the selected assets, each with the same content as in a normal export.
- `SelectedOnlyExporter` (ours) wraps the exporters that add assets: materials, skeletal and static meshes, Houdini and IR meshes, geometry collections. It hands the real exporter a
  stand-in session whose `Add` does nothing. Everything else (textures, animations, grooms...) adds nothing and is queued as usual. FModel's own menus are unaffected.
- **What gets lost:** a glTF mesh keeps its look, since materials and textures are inside the file. A USD mesh still points to its material files, which are only there if they're exported too;
  a USD material leaves out textures that aren't. Materials in the other formats are JSON and name their textures either way.
- **What an upstream merge can break:** a new member in `IExportSession` is a compile error in `SelectedOnlyExporter`, unless upstream gives it a default body (as the new `ResolveOutputPath` in CUE4Parse `master`): pass it on there. A new kind of exporter that adds assets, or additions by another way than
  `Add`, would still compile. For meshes, materials, textures and animations `bp-tests.sh exports` notices (`ENVIRONMENT.md` §4); run it after an upstream sync.

### Measured (2026-12-26, outside FModel, all nodes of a graph)
| Graph | Assets | Queue raw | Queue converted | Held in memory until exported |
|---|---|---|---|---|
| Wild Omission `DT_Items`, depth 2 | 514 | 2 ms | 349 in 0.3 s | 23 MB |
| Wild Omission `DT_Items`, depth 5 | 821 | 2 ms | 495 in 0.7 s | 67 MB |
| The Isle `BP_TestHuman`, depth 5 | 2,000 | 8 ms | 44 in 2 s | 3 MB (server: no pixels or meshes) |

Exporting the 821 took 5 s with a peak of 1.2 GB for the whole process; that's FModel's exporters, not the queueing. One asset at a time instead of the queue: 23 s instead of 5 s for 139
assets, 114 s instead of 6 s for 495, because nothing runs in parallel and shared textures are exported again for every material.

### Checked (step 1)
In FModel under Wine with Wild Omission: the graph stays open; 49 nodes gave 27 converted and then 22 raw with 27 reported as already queued, exported as 91 files' worth of assets (1 failed: a render
target, which has no picture in it); all 113 textures through the Type filter; refused while an export runs; Esc halfway; a copy with damaged data: 34 skipped with their reasons, 465 queued.

### Checked (full chain)
In FModel under Wine with The Isle: `BP_3DCharacter` alone and all 5 nodes of a graph (8,279 assets each): question shown, down to level 2 (361), Cancel and × (nothing happens), Export all with
Esc halfway; all 8,279 raw exported in 13 s, 0 failed. A chain of 6 goes through without a question.

### Checked (selected only)
- Wild Omission, 125 meshes, materials, textures and animations in each mesh format: 125 exported instead of 157, all files identical to the normal export except one USD material without its
  texture. glTF can't export animations (25 failed, with and without strict).
- In FModel under Wine, the 49 nodes from step 1: 27 exported instead of 91, 0 failed. Ctrl+click on empty space clears; plain click and Ctrl+Shift+click don't.

## 13. FModel's main window
**Ctrl+`** hides the side panel (Archives, Folders, Packages) and brings it back at the width it had, on the current folder.
- Not saved: the panel has the Load button, so FModel always starts with it. The first time per session, the log says how to get it back.
- The keys for its tabs (A / D) show it too. Folders can still be browsed on the right side, and "Go To" works.
- Code: `MainWindow.SidePanel.cs`, ours. In `MainWindow.xaml.cs` one call (before `InitializeComponent`, so that it sees keys first); nothing in the XAML.
- Also there: **Ctrl+A in the graphs** was taken by the window for "previous tab" unless the Archives tab was open (`Hotkey.IsTriggered` ignores extra modifiers). One condition in `OnWindowKeyDown` leaves it to them.
