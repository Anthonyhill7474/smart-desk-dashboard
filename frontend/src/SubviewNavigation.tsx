import { useId, useRef, type KeyboardEvent, type PointerEvent, type ReactNode } from 'react';

type Subview<Id extends string> = {
  id: Id;
  label: string;
  content: ReactNode;
};

type SubviewNavigationProps<Id extends string> = {
  heading: ReactNode;
  label: string;
  views: readonly Subview<Id>[];
  activeId: Id;
  onSelect: (id: Id) => void;
  feedback?: ReactNode;
};

const interactive = [
  'a[href]', 'button', 'input', 'select', 'textarea', 'label', 'summary', 'audio[controls]', 'video[controls]',
  '[contenteditable]', '[tabindex]:not([data-subview-scroll])', '[role="button"]', '[role="link"]', '[role="slider"]',
  '[role="scrollbar"]', '[role="textbox"]', '[role="combobox"]', '[role="checkbox"]', '[role="switch"]',
  '[data-subview-no-swipe]',
].join(', ');

function startsOnControl(event: PointerEvent<HTMLDivElement>) {
  const panel = event.currentTarget;
  if (!(event.target instanceof Element)) return true;

  for (let node: Element | null = event.target; node && node !== panel; node = node.parentElement) {
    if (node.matches(interactive)) return true;

    // A press in a native scrollbar gutter can target the scrolling element.
    if (node instanceof HTMLElement) {
      const { left, top } = node.getBoundingClientRect();
      const x = event.clientX - left - node.clientLeft;
      const y = event.clientY - top - node.clientTop;
      if ((node.scrollHeight > node.clientHeight && (x < 0 || x >= node.clientWidth))
        || (node.scrollWidth > node.clientWidth && (y < 0 || y >= node.clientHeight))) return true;
    }
  }
  return false;
}

export function SubviewNavigation<Id extends string>({
  heading, label, views, activeId, onSelect, feedback,
}: SubviewNavigationProps<Id>) {
  const id = useId();
  const start = useRef<{ pointerId: number; x: number; y: number; view: Id } | null>(null);
  const activeIndex = views.findIndex(view => view.id === activeId);

  function select(index: number, focus: boolean) {
    start.current = null;
    const view = views[index];
    if (!view) return;
    if (focus) document.getElementById(`${id}-tab-${view.id}`)?.focus({ preventScroll: true });
    onSelect(view.id);
  }

  function onTabKey(event: KeyboardEvent<HTMLButtonElement>, index: number) {
    let next: number;
    switch (event.key) {
      case 'ArrowLeft': next = index - 1; break;
      case 'ArrowRight': next = index + 1; break;
      case 'Home': next = 0; break;
      case 'End': next = views.length - 1; break;
      default: return;
    }
    event.preventDefault();
    select(next, true);
  }

  function beginGesture(event: PointerEvent<HTMLDivElement>) {
    if (start.current || !event.isPrimary) {
      start.current = null;
      return;
    }
    if ((event.pointerType !== 'touch' && event.pointerType !== 'pen')
      || event.button !== 0 || startsOnControl(event)) return;

    start.current = { pointerId: event.pointerId, x: event.clientX, y: event.clientY, view: activeId };
  }

  function cancelGesture(event: PointerEvent<HTMLDivElement>) {
    if (start.current?.pointerId === event.pointerId) start.current = null;
  }

  function endGesture(event: PointerEvent<HTMLDivElement>) {
    const origin = start.current;
    if (!origin || origin.pointerId !== event.pointerId) return;
    start.current = null;
    if (origin.view !== activeId) return;

    const dx = event.clientX - origin.x;
    const dy = event.clientY - origin.y;
    if (Math.abs(dx) < 60 || Math.abs(dx) <= 1.5 * Math.abs(dy)) return;
    const focus = document.activeElement;
    select(activeIndex + (dx < 0 ? 1 : -1),
      event.currentTarget.contains(focus) || focus?.id === `${id}-tab-${activeId}`);
  }

  return (
    <>
      <div className="subview-header">
        {heading}
        <div className="subview-tabs" role="tablist" aria-label={label}>
          {views.map((view, index) => (
            <button key={view.id} id={`${id}-tab-${view.id}`} type="button" role="tab"
              aria-selected={view.id === activeId} aria-controls={`${id}-panel-${view.id}`}
              tabIndex={view.id === activeId ? 0 : -1}
              onClick={() => select(index, false)} onKeyDown={event => onTabKey(event, index)}>
              {view.label}
            </button>
          ))}
        </div>
      </div>
      {views.map(view => (
        <div key={view.id} id={`${id}-panel-${view.id}`} role="tabpanel" aria-labelledby={`${id}-tab-${view.id}`}
          hidden={view.id !== activeId} tabIndex={0} className="subview-panel"
          onPointerDown={beginGesture} onPointerUp={endGesture} onPointerCancel={cancelGesture}
          onLostPointerCapture={cancelGesture} onPointerLeave={cancelGesture}>
          {view.id === activeId && <>{feedback}{view.content}</>}
        </div>
      ))}
    </>
  );
}
