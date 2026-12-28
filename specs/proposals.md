# Viewer proposals (not scheduled)

Ideas put forward but not approved for work yet. Older ones are in `specs/viewer-features-v1.md` §8 (Backburner).
This file lives in Civ01/FModel (`specs/`); the claude.ai project holds a copy.

## BP graph: macros of the game
- Found 2026-12-28 in `BP_HallucinationFog` and `BP_BurrowBase` (viewer spec §5.9). The compiler replaces a macro with its content, so the graph is complete but warns.
- **Today:** the macro's content is drawn, as in the editor when you open a macro: `Length > 0` → Branch → two Assign nodes on one "Local Bool" node → the paths meet again. The banner says "probably some unknown macro or
  unsupported special node". Copying skips the Local Bool and the Assign nodes, so there the flow has a hole.
- **A. Say what it is (small):** a compiler bool that a Branch sets to true on one side and false on the other is a macro's local variable. Same nodes as today, but a note instead of the warning: "content of a macro, its name
  isn't in cooked games". Works for any macro of this kind.
- **B. Put it back together:** one node with a made-up name ("Macro: random array item") from a pattern. Nicer to read, but the name is a guess, and it only helps with this one macro.

## BP graph: Shift-drag moves a node with everything wired to it
- Proposed 2026-12-21; user: not for now, keep as a proposal.
- **What:** Shift+left-drag on a node also moves the nodes connected to it, without selecting them first.
- **Today:** left-drag moves one node, or the whole selection if the node is selected (Ctrl+drag a box, Ctrl+click). That already covers most cases. Added in FModel `feature/bp-graph` `1379e13`.
- **To decide:** how far "connected" reaches: direct neighbours only, everything downstream, or the whole connected group. In an event graph the whole group can be nearly everything.
- **Where:** `BlueprintGraphScene.BeginDrag` picks the nodes to move, so only that set changes; `SkiaCanvasView` passes the modifier.
