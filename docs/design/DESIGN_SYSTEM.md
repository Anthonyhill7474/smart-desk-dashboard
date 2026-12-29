# Smart Desk Dashboard — Product Design System
**Version 0.2 · General direction approved; individual screens under review · 1024 × 600 logical pixels**

## Intent
A calm desk instrument, not a miniature web browser. Information first, controls second, styling third. Use the display as an ambient companion: it should remain readable from a seated position and not demand attention. This is an original interface informed by familiar touch gestures, not a replica of any proprietary app.

## Visual direction
**Carbon** is warm dark, **Paper** warm light, and **Midnight** cool dark.
All three are approved palette options for a single semantic-token system.
The values below are v0.2 visual references, not final per-screen approval;
validate contrast in actual component states and document any necessary
adjustments. Automatic Paper/Carbon scheduling and fixed selection are
specified in [README.md](README.md) and [Settings](modules/settings.md).

| Token | Carbon | Paper | Midnight |
|---|---|---|---|
| background | #101313 | #F5F3EB | #111723 |
| surface | #181C1C | #EAE7DF | #192232 |
| raised surface | #202626 | #DFDDD4 | #222D41 |
| primary text | #F2F2E9 | #252C28 | #EDF1FA |
| secondary text | #A0ACA8 | #53615A | #A9B5CC |
| border | #303838 | #CBCFC5 | #34435E |
| accent | #B6E5C7 | #246B4D | #B4C8FC |
| accent text | #15251D | #FFFFFF | #17253D |

Use semantic tokens and locally available fonts; prefer a locally bundled, appropriately licensed Inter, or system sans fallback. No remote font dependency. Numbers use tabular numerals when clocks, timers, prices and progress update. Avoid all-uppercase prose; uppercase is reserved for short metadata labels.

### Type ramp (CSS px)
- 96–112: hero clock or timer only.
- 48–56: hero track title, key metric.
- 36–40: screen heading / high-emphasis lyric.
- 24–28: section heading / secondary lyric.
- 16–20: normal content and controls.
- 14–16: supporting text, timestamps, navigation.
- 12: compact metadata only; never critical information.
Use 1.15–1.5 line height; wrap or truncate long labels intentionally, with access to the full text. The mockups are reference compositions; validate actual typography on the physical display.

### Layout
- Fixed target 1024 × 600, landscape, full-screen kiosk. No browser chrome.
- 36 px outer side margins, 24 px top; bottom app rail approximately 76 px. Main content and rail never overlap.
- 8 px base spacing grid (4 px for small refinements); use 12–24 px gaps, 16 px panel corner radius, restrained one-pixel borders.
- Use one dominant element per view. Avoid excessive cards, drop shadows, decorative badges, gradients across the entire UI and gratuitous headings.
- The gallery proposes a persistent rail for up to eight planned modules; its exact layout remains under review. Preserve backend ordering and only expose registered/available modules. Home is always directly accessible; active app and selected subview are distinct. Page-order configuration remains gated by F067.
- Use consistent icon family (licensed local SVG icon library or existing icons) and visible text labels. Symbols in mockups are placeholders.
- Interactive hit areas at least 48 × 48 CSS px, with comfortable spacing. A smaller visible icon may sit inside a larger button.
- Keep core interactions operable without hover, tooltips, or a physical keyboard. Keyboard focus remains visible.
- Ensure text contrast at least 4.5:1 for normal text and 3:1 for large text and essential UI controls; audit actual states, including artwork-derived colours.

### Motion
Use transitions sparingly; 180–240 ms between subviews and 100–150 ms press feedback are reference ranges, not mandatory effects. Respect prefers-reduced-motion, including theme and lyric transitions, and provide an immediate/no-motion alternative. No constantly moving decorative elements. Auto-scrolling lyrics are functional, not decorative. Preserve scrolling and reading position during network updates.

### State design
Always cover loading, connected, stale, empty, disconnected, unavailable, permission denied, and errors as applicable. Keep global navigation visible. Stale data displays its actual last-update time. Use text and icon, not colour alone. Avoid generic skeletons that replace usable cached data. Retry only when safe; preserve existing provider and approval gates.

### Design verification
Every applicable UI feature must name its screen IDs and follow the committed
1024 × 600 [reference PNGs](README.md#reference-screenshots), noting whether
its specific layout is still under review. Coding agents view the PNGs; they
do not render in a browser. Comparing the implemented UI with a reference
requires a rendered application screenshot and is otherwise left to owner
review. Independent host browser checks verify
normal and applicable loading, empty, stale, disconnected and error states,
long content, contrast, keyboard access, touch target size and no
clipping/overlap; they are not a pixel-perfect approval. Review reduced motion
and gesture conflicts. Check navigation stays reachable. Record the version,
deviations and any unrendered reference rather than claiming visual inspection.
Actual brightness, scaling, touch performance and legibility require Pi
testing. No screenshot may contain live personal content or credentials.
