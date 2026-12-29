"""Exercise daily priorities with synthetic HTTP states at 1024 × 600."""

import re
from urllib.parse import urlsplit

from playwright.sync_api import expect

from dashboard_scenarios import expect_controls_fit, touch_page
from design_tokens_scenarios import PALETTES, expect_contrast, expect_controls_accessible, expect_rail_layout
from subview_scenarios import pointer_drag


def verify_priorities(page, url):
    page.emulate_media(reduced_motion="reduce")
    active = "productivity"
    palette = "carbon"
    stage = "loading"
    task_state = "ready"
    timer_state = "ready"
    long_title = "ReviewTheSyntheticPriorityWithAnUnbrokenTitle" * 5
    tasks = [
        {"id": "review", "title": long_title, "isCompleted": False},
        {"id": "check", "title": "Check the dashboard", "isCompleted": True},
        {"id": "plan", "title": "Plan the next session", "isCompleted": False},
    ]

    def fixture(route):
        nonlocal active
        path = urlsplit(route.request.url).path
        if path == "/api/navigation":
            if route.request.method == "PUT":
                active = route.request.post_data_json["pageId"]
            route.fulfill(json={"activePageId": active, "pages": [
                {"id": "home", "label": "Home"}, {"id": "productivity", "label": "Productivity"},
            ]})
        elif path == "/api/settings/preferences":
            route.fulfill(json={"timeZone": "Australia/Melbourne", "appearance": {
                "mode": "fixed", "fixedPalette": palette, "dayPalette": "paper",
                "dayStart": "07:00", "nightPalette": "carbon", "nightStart": "21:00",
            }})
        elif path == "/api/focus-timer":
            if timer_state == "offline":
                route.abort("internetdisconnected")
            elif timer_state == "long":
                route.fulfill(json={"sessionId": 1, "status": "Idle", "remainingMs": 2_147_483_647_000,
                                    "durationSeconds": 2_147_483_647})
            else:
                route.fulfill(json={"sessionId": 1, "status": "Paused", "remainingMs": 90000, "durationSeconds": 120})
        elif path == "/api/tasks":
            if task_state == "offline":
                route.abort("internetdisconnected")
            elif task_state == "empty":
                route.fulfill(json=[])
            else:
                route.fulfill(json=tasks)
        elif path == "/api/tasks/priorities":
            if stage == "loading":
                return
            if stage == "empty":
                route.fulfill(json={
                    "date": "2026-12-29", "refreshAfterMs": 120000, "priorities": [], "availableTasks": [],
                })
            elif stage == "offline":
                route.abort("internetdisconnected")
            else:
                route.fulfill(json={
                    "date": "2026-12-29", "refreshAfterMs": 120000,
                    "priorities": tasks, "availableTasks": [{"id": "sort", "title": "Sort fixture notes", "isCompleted": False}],
                })
        elif path == "/api/tasks/priorities/2026-12-29/review":
            assert route.request.method == "DELETE"
            route.fulfill(status=503)
        else:
            route.fulfill(status=404)

    page.route("**/api/**", fixture)
    page.route_web_socket("**/api/dashboard/updates", lambda socket: None)
    page.goto(url, wait_until="domcontentloaded")

    main = page.get_by_role("main")
    tablist = main.get_by_role("tablist", name="Productivity views")
    focus = tablist.get_by_role("tab", name="Focus")
    priorities = tablist.get_by_role("tab", name="Priorities")
    panel = main.get_by_role("tabpanel", name="Priorities")
    nav = page.get_by_role("navigation", name="Dashboard", exact=True)
    dashboard = page.locator(".dashboard")
    expect(main.get_by_role("timer")).to_have_text("1:30")
    with page.expect_request("**/api/tasks/priorities"):
        focus.press("End")
    expect(priorities).to_be_focused()
    expect(priorities).to_have_css("outline-style", "solid")
    expect(priorities).to_have_attribute("aria-selected", "true")
    expect(panel.get_by_text("Loading daily priorities…")).to_be_visible()
    focus.tap()
    stage = "empty"
    priorities.tap()
    expect(panel.get_by_text("No priorities today.")).to_be_visible()

    stage = "offline"
    nav.get_by_role("button", name="Home", exact=True).tap()
    nav.get_by_role("button", name="Productivity", exact=True).tap()
    expect(priorities).to_have_attribute("aria-selected", "true")
    expect(panel.get_by_text("Daily priorities are unavailable.")).to_be_visible()

    stage = "ready"
    panel.get_by_role("button", name="Retry").tap()
    expect(panel.get_by_role("heading", name=long_title)).to_be_visible()
    expect(panel.get_by_text("Completed", exact=True)).to_be_visible()
    picker = panel.get_by_label("Task to prioritise")
    picker.select_option("sort")
    pointer_drag(picker, 160, 160, 110)
    expect(priorities).to_have_attribute("aria-selected", "true")
    expect(picker).to_have_value("sort")

    for palette in PALETTES:
        page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
        expect(dashboard).to_have_css("background-color", PALETTES[palette])
        expect_controls_accessible(dashboard)
        expect_rail_layout(nav)
        assert panel.evaluate("""element => {
            const rail = document.querySelector('.dashboard__nav').getBoundingClientRect();
            return [...element.querySelectorAll('li')].every(card => {
                const box = card.getBoundingClientRect();
                return card.scrollWidth <= card.clientWidth && box.bottom <= rail.top;
            });
        }""")

    remove = panel.get_by_role("button", name=f"Remove priority for {long_title}", exact=True)
    remove.tap()
    expect(panel.get_by_text("Could not update daily priorities.", exact=False)).to_be_visible()
    expect(panel.get_by_text("Showing the last loaded list", exact=False)).to_be_visible()
    expect(remove).to_be_disabled()
    panel.get_by_role("button", name="Retry").tap()
    expect(remove).to_be_enabled()
    assert main.evaluate("element => element.getAnimations({subtree: true}).length === 0")

    pointer_drag(panel.get_by_role("heading", name=long_title), 180, 195, 100)
    expect(main.get_by_role("tab", name="Tasks", exact=True)).to_have_attribute("aria-selected", "true")
    expect(main.get_by_label("Task title")).to_be_visible()
    focus.tap()
    expect(main.get_by_role("timer")).to_have_text("1:30")
    page.reload(wait_until="domcontentloaded")
    expect(focus).to_have_attribute("aria-selected", "true")

    # Each view stays usable when another view can't load.
    task_state = timer_state = "offline"
    task_tab = tablist.get_by_role("tab", name="Tasks")
    task_tab.tap()
    task_panel = main.get_by_role("tabpanel", name="Tasks")
    expect(main.get_by_role("heading", name="Tasks", level=1)).to_be_visible()
    expect(task_panel.get_by_text("Tasks unavailable.", exact=True)).to_be_visible()
    task_state = "empty"
    task_panel.get_by_role("button", name="Retry").tap()
    expect(task_panel.get_by_text("No tasks yet.", exact=True)).to_be_visible()
    focus.tap()
    timer_panel = main.get_by_role("region", name="Focus timer")
    expect(timer_panel.get_by_text("Focus timer unavailable.", exact=True)).to_be_visible()
    timer_state = "ready"
    timer_panel.get_by_role("button", name="Retry").tap()
    expect(timer_panel.get_by_role("timer")).to_have_text("1:30")

    task_state = "ready"
    tasks.extend({"id": f"task-{i}", "title": f"Fixture task {i}", "isCompleted": False} for i in range(12))
    task_tab.tap()
    task_list = task_panel.get_by_role("list", name="Local tasks")
    completion = task_panel.get_by_role("region", name="Task completion")
    expect(completion.get_by_text("1 of 15 complete")).to_be_visible()
    expect(completion.get_by_role("progressbar")).to_have_attribute("max", "15")
    for palette in PALETTES:
        page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
        expect(dashboard).to_have_css("background-color", PALETTES[palette])
        expect_contrast(completion.get_by_text("1 of 15 complete"), "color", 4.5)
        expect(completion.get_by_role("progressbar")).to_be_in_viewport(ratio=0.99)
        expect_rail_layout(nav)
    task_panel.get_by_label("Task title").focus()
    page.keyboard.press("Tab")
    expect(task_list).to_be_focused()
    expect(task_list).to_have_css("outline-style", "solid")
    pointer_drag(task_list.get_by_text(long_title, exact=True), 180, 240, 20, -120)
    expect(task_tab).to_have_attribute("aria-selected", "true")
    task_list.press("End")
    last_task = task_list.get_by_role("button", name="Remove Fixture task 11", exact=True)
    expect(last_task).to_be_in_viewport(ratio=0.99)
    expect_controls_fit(page, task_panel.get_by_role("button", name="Add task").locator(".."))
    expect_rail_layout(nav)

    priorities.tap()
    cards = panel.get_by_role("list", name="Daily priorities")
    expect(cards.get_by_role("listitem")).to_have_count(15)
    panel.get_by_label("Task to prioritise").focus()
    page.keyboard.press("Tab")
    expect(cards).to_be_focused()
    expect(cards).to_have_css("outline-style", "solid")
    cards.press("End")
    expect(cards.get_by_role("button", name="Remove priority for Fixture task 11", exact=True)).to_be_in_viewport(ratio=0.99)
    expect_rail_layout(nav)

    timer_state = "long"
    focus.tap()
    countdown = timer_panel.get_by_role("timer")
    expect(countdown).to_have_text("596523:14:07")
    assert countdown.evaluate("node => node.scrollWidth <= node.clientWidth")
    expect_controls_fit(page, timer_panel)


def verify_focus_summaries(page, url):
    page.clock.install()
    page.emulate_media(reduced_motion="reduce")
    title = "FixturePlanningWithAnUnbrokenTitle" * 7
    event = {
        "id": "planning", "seriesId": None, "kind": "timed", "title": title,
        "start": "2026-12-29T13:00:00+11:00", "end": "2026-12-29T13:30:00+11:00",
        "eventTimeZone": "Australia/Melbourne",
    }
    priorities = [
        {"id": "review", "title": "Review notes", "isCompleted": True},
        {"id": "plan", "title": "Plan session", "isCompleted": False},
    ]
    active = "productivity"
    palette = "carbon"
    priority_state = "loading"
    calendar_state = "loading"
    held = {}

    def fixture(route):
        nonlocal active
        path = urlsplit(route.request.url).path
        if path == "/api/navigation":
            if route.request.method == "PUT":
                active = route.request.post_data_json["pageId"]
            route.fulfill(json={"activePageId": active, "pages": [
                {"id": "home", "label": "Home"}, {"id": "calendar", "label": "Calendar"},
                {"id": "productivity", "label": "Productivity"},
            ]})
        elif path == "/api/settings/preferences":
            route.fulfill(json={"timeZone": "Australia/Melbourne", "appearance": {
                "mode": "fixed", "fixedPalette": palette, "dayPalette": "paper",
                "dayStart": "07:00", "nightPalette": "carbon", "nightStart": "21:00",
            }})
        elif path == "/api/focus-timer":
            route.fulfill(json={"sessionId": 0, "status": "Idle", "remainingMs": 1500000, "durationSeconds": 1500})
        elif path == "/api/tasks/priorities":
            if priority_state == "loading":
                held["priorities"] = route
            elif priority_state == "offline":
                route.abort("internetdisconnected")
            else:
                route.fulfill(json=priority_snapshot())
        elif path == "/api/calendar":
            if calendar_state == "loading":
                held["calendar"] = route
            elif calendar_state == "error":
                route.fulfill(status=500)
            else:
                route.fulfill(json=calendar_snapshot())
        elif path == "/api/tasks":
            route.fulfill(json=priorities)
        elif path == "/api/health":
            route.fulfill(json={"status": "healthy"})
        else:
            route.fulfill(status=404)

    def priority_snapshot():
        return {"date": "2026-12-29" if priority_state == "ready" else "2026-12-30", "refreshAfterMs": 120000,
                "priorities": priorities if priority_state == "ready" else [], "availableTasks": []}

    def calendar_snapshot():
        occurrences = [event] if calendar_state == "ready" else []
        return {"date": "2026-12-29", "endDateExclusive": "2027-01-05", "displayTimeZone": "Australia/Melbourne",
                "status": "available" if occurrences else "empty", "today": occurrences, "upcoming": occurrences}

    page.route("**/api/**", fixture)
    page.route_web_socket("**/api/dashboard/updates", lambda socket: None)
    page.goto(url, wait_until="domcontentloaded")
    main = page.get_by_role("main")
    priority_summary = main.get_by_role("region", name="Today’s priorities")
    next_event = main.get_by_role("region", name="Next event")
    timer = main.get_by_role("region", name="Focus timer")
    tabs = main.get_by_role("tablist", name="Productivity views")
    nav = page.get_by_role("navigation", name="Dashboard", exact=True)
    dashboard = page.locator(".dashboard")
    expect(priority_summary.get_by_text("Loading daily priorities…")).to_be_visible()
    expect(next_event.get_by_text("Loading calendar…")).to_be_visible()
    expect_controls_fit(page, timer, tabs, nav)

    priority_state = calendar_state = "ready"
    held["priorities"].fulfill(json=priority_snapshot())
    held["calendar"].fulfill(json=calendar_snapshot())
    expect(priority_summary.get_by_text("1 of 2 complete · 1 open")).to_be_visible()
    expect(next_event.get_by_text("Sample calendar", exact=True)).to_be_visible()
    for palette in PALETTES:
        page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
        expect(dashboard).to_have_css("background-color", PALETTES[palette])
        expect_controls_fit(page, timer, tabs, nav)
        expect_rail_layout(nav)
        expect_contrast(priority_summary.get_by_text("1 of 2 complete · 1 open"), "color", 4.5)
        expect_contrast(next_event.get_by_text(title, exact=True), "color", 4.5)
        expect(next_event.get_by_text(title, exact=True)).to_be_in_viewport(ratio=0.99)
        assert next_event.evaluate("el => el.scrollWidth <= el.clientWidth")
    assert main.evaluate("el => el.getAnimations({subtree: true}).length === 0")

    duration = timer.get_by_label("Duration (seconds)")
    duration.focus()
    duration.press("ArrowUp")
    expect(duration).to_be_focused()
    expect(duration).to_have_css("outline-style", "solid")
    pointer_drag(duration, 100, 100, 90)
    focus = tabs.get_by_role("tab", name="Focus")
    expect(focus).to_have_attribute("aria-selected", "true")

    priority_state = "offline"
    calendar_state = "error"
    page.clock.fast_forward(121000)
    expect(priority_summary.get_by_text("Daily priorities are unavailable.")).to_be_visible()
    expect(priority_summary.get_by_text("Last loaded for 2026-12-29", exact=False)).to_be_visible()
    expect(priority_summary.get_by_text("1 of 2 complete · 1 open")).to_be_visible()
    expect(priority_summary.locator("time")).to_have_attribute("datetime", re.compile(r"^\d{4}-\d{2}-\d{2}T"))
    expect(next_event.get_by_text("Could not load the calendar.")).to_be_visible()
    expect(next_event.get_by_text("Calendar data is stale.", exact=False)).to_be_visible()
    expect(next_event.locator("time")).to_have_attribute("datetime", re.compile(r"^\d{4}-\d{2}-\d{2}T"))
    expect(next_event.get_by_text(title, exact=True)).to_be_visible()
    expect_controls_fit(page, timer, tabs, nav)

    priority_state = calendar_state = "empty"
    priority_summary.get_by_role("button", name="Retry").tap()
    next_event.get_by_role("button", name="Retry").tap()
    expect(priority_summary.get_by_text("No priorities today.")).to_be_visible()
    expect(next_event.get_by_text("No upcoming events in the next seven days.")).to_be_visible()
    touch_page(page, "Home")
    expect(priority_summary.get_by_text("No priorities today.")).to_be_visible()
    expect(next_event.get_by_text("No upcoming events in the next seven days.")).to_be_visible()
