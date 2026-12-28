# Viewer proposals (not scheduled)

Ideas put forward but not approved for work yet. Older ones are in `specs/viewer-features-v1.md` §8 (Backburner).
This file lives in Civ01/FModel (`specs/`); the claude.ai project holds a copy.

## BP graph: Shift-drag moves a node with everything wired to it
- Proposed 2026-12-21; user: not for now, keep as a proposal.
- **What:** Shift+left-drag on a node also moves the nodes connected to it, without selecting them first.
- **Today:** left-drag moves one node, or the whole selection if the node is selected (Ctrl+drag a box, Ctrl+click). That already covers most cases. Added in FModel `feature/bp-graph` `1379e13`.
- **To decide:** how far "connected" reaches: direct neighbours only, everything downstream, or the whole connected group. In an event graph the whole group can be nearly everything.
- **Where:** `BlueprintGraphScene.BeginDrag` picks the nodes to move, so only that set changes; `SkiaCanvasView` passes the modifier.
