"""Exercise daily priorities with synthetic HTTP states at 1024 × 600."""

from urllib.parse import urlsplit

from playwright.sync_api import expect

from design_tokens_scenarios import PALETTES, expect_controls_accessible, expect_rail_layout
from subview_scenarios import pointer_drag


def verify_priorities(page, url):
    page.emulate_media(reduced_motion="reduce")
    active = "productivity"
    palette = "carbon"
    stage = "loading"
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
            route.fulfill(json={"sessionId": 1, "status": "Paused", "remainingMs": 90000, "durationSeconds": 120})
        elif path == "/api/tasks":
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
