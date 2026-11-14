# Fast 2D GUI path ("slipstream")

Opt-in, per section. First consumer: the Properties editor (`IPropertiesEditor` scroller).

## Decision: why not a second `RenderFast` renderer
The draw backend (`Draw2D` -> command list -> `Draw2DState` batcher, bindless cross-texture batching, CPU clipping)
was already cheap. Measured cost was *structural*: every row of every expanded category recorded each frame,
a 4x4 transform + scissor per control, 4 forced `Flush()` per scroll container, and ~64 batch splits per frame from
alternating `BlendMode.Solid` / `Alpha` draws. A parallel renderer would have meant re-implementing every
control's `OnRender` (6k lines in the properties editor alone) and keeping two looks in sync. Instead the same
controls render in a *mode* of the same recorder, so look and behaviour stay identical and the section still goes
through ONE command list (a texture cache can later redirect it with `TryPushUiColorTarget` before `BeginFastSection`).

## What a fast section does
* ONE clip rectangle (CPU scissor cascade of depth 1). Nested `ClipsContent` scissors are skipped when the control
  says it is redundant (`UIControl.FastClipRedundant`).
* Translate-only transforms: `UIControl.RenderCore` uses `Draw2D.PushTranslate(x,y)` (no 4x4 multiply). A rotated /
  3D-rotated control still works: it takes the general matrix and disables culling beneath it.
* Culling: any axis-aligned control (and its whole subtree) fully outside the section clip (+64px margin) is not recorded.
  Zero-size overlay controls are never culled.
* `Solid` blends are folded into `Alpha` (opcode `SetFastMode`), so text, fills, gradients, rounded rects share a batch.
* No forced flushes.

## API
```csharp
// Draw2D
bool Draw2D.BeginFastSection(Vector2 clipPos, Vector2 clipSize); // false if already inside one (then don't End)
void Draw2D.EndFastSection();
bool Draw2D.InFastSection; Vector4 FastClip; Vector2 FastOrigin; int FastCulledCount;
void Draw2D.PushTranslate(float x, float y);
// UIControl
Func<bool>? UIControl.FastClipRedundant;      // skip this ClipsContent scissor inside a fast section
static bool UIControl.FastGuiEnabled;         // global A/B / emergency switch (default true)
// IScrollContainer
bool IScrollContainer.FastSection;            // easiest opt-in: everything inside the scroller
```

## Adopting it in another panel
1. Scroll-based panel: set `FastSection = true` on its `IScrollContainer`. Done.
2. Custom panel: in `OnRender`, `if (renderer.BeginFastSection(pos, size)) { try { render children } finally { renderer.EndFastSection(); } }`.
3. Clipping child containers that cannot overflow their own bounds (collapsible groups, list bodies):
   `child.FastClipRedundant = () => !animating;`.
4. Avoid in a section: draws that must escape the clip (popups, tooltips - render them outside the section),
   blur/glitch pipelines (they use the hardware scissor), `Solid` with intentionally different alpha-write behaviour.
5. Verify: `GuiTests --filter "fast path pixels"` style pixel compare (see `GuiTests/Benchmarks/PropertiesEditorBench.cs`).

## Future texture cache
A section renders through one command list; wrap `BeginFastSection..EndFastSection` in a render-target push sized to
the section and redraw only when dirty.

## Measurements (headless offscreen, 380x700 panel, Release, TieredCompilation off)
| scenario (controls) | draw calls | CPU record / frame | total / frame |
|---|---|---|---|
| Complex240, legacy (1886) | 74 | 1333 us | 1542 us |
| Complex240, fast | 2 | 214 us | 336 us |
| Complex240 scrolled 40%, legacy | 73 | 1403 us | 1605 us |
| Complex240 scrolled 40%, fast | 2 | 251 us | 398 us |
| GameLight3D (147), legacy / fast | 67 / 2 | 271 / 245 us | 466 / 414 us |
Output is pixel-identical to the legacy path (0 differing bytes in all four compare tests).
