# Interaction contract — v0.2

The global/navigation principles and accessible alternatives are approved;
individual layouts and new physical mappings remain under review.

- Preserve existing physical button and encoder mappings initially. App rail touch, button 1 Home, button 2 next app, and button 3 previous app keep existing backend-authoritative semantics. Global app ordering respects validated settings.
- Each module can have a local subview. Tap accessible labelled tabs or an equivalent control, or horizontally swipe non-interactive content, to traverse adjacent subviews. Indicate the active view and keyboard focus. Proposed convention: left reveals the next view and right the previous view; confirm any material interaction change with the owner.
- Keep horizontal track/volume controls and vertical lyrics/list/calendar scrolling distinct from page gestures. Never intercept gestures beginning on buttons, sliders, scrollbars or inputs. Cancel on pointer cancellation, ambiguous direction or insufficient movement, and do not switch on a cancelled gesture. Thresholds (initial proposal: ≥ 60 px and horizontal movement > 1.5 × vertical) need owner review. Tabs remain available if gestures are disabled.
- Prefer view-local UI state for presentation-only subview, scroll and animation unless shared hardware actions require backend awareness. Do not duplicate business state or disrupt SignalR. If encoder mappings vary by subview, define and test an explicit backend contract.
- Preserve Spotify button 4 previous, 5 next, encoder rotate volume, press play/pause across music subviews by default. No lyric seek unless permitted and implemented explicitly.
- Calendar encoder scrolls; weather navigates forecast sections as approved; focus encoder adjusts duration and press starts/pauses/resumes. Any new contextual mapping requires owner approval and documentation.
- RGB is subtle status feedback, not the only indication. Preserve timer and unavailable-hardware precedence.
- Fixed or scheduled appearance updates every module in place without reloading,
  resetting application/subview state or interrupting playback and focus.
  Settings previews changes immediately and temporarily. Apply saves valid
  preferences; Cancel restores saved settings and their effective theme at the
  current time. Respect reduced motion.
- Real playback, Google authorization, market/health data and weather are outside the visual mock. Use fixtures in all design tests.
- Avoid exposing debug/simulator controls in production. Mockups depict the product, not the development simulator.
