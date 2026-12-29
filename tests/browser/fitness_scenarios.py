"""Fitness charts, summaries and state transitions using synthetic records."""

from playwright.sync_api import expect

from dashboard_scenarios import dashboard_navigation, expect_active, expect_controls_fit, touch_page
from design_tokens_scenarios import expect_contrast, expect_rail_layout
from subview_scenarios import pointer_drag


def verify_fitness(page, url):
    page.emulate_media(reduced_motion="reduce")
    response = page.request.get(f"{url}/api/fitness")
    assert response.ok and response.headers["cache-control"] == "no-store"
    snapshot = response.json()
    long_name = "SyntheticTrainingSession" * 12
    private_detail = "Synthetic spreadsheet identifier must remain private"
    empty = {key: [] for key in snapshot if key != "status"}
    stage = "loading"
    pending = []
    console = []
    page.on("console", lambda message: console.append(message.text))
    page.on("pageerror", lambda error: console.append(str(error)))

    def reply(route):
        assert route.request.method == "GET"
        if stage == "loading":
            pending.append(route)
        elif stage == "offline":
            route.abort("internetdisconnected")
        elif stage == "error":
            route.fulfill(status=500, json={"detail": private_detail})
        elif stage == "empty":
            route.fulfill(json={**empty, "status": "empty"})
        elif stage == "invalid":
            route.fulfill(json={**empty, "status": "invalid", "issues": [{"detail": private_detail}]})
        elif stage == "long":
            route.fulfill(json={**snapshot, "trainingSessions": [*snapshot["trainingSessions"],
                                                                {"date": "2026-03-12", "name": long_name}]})
        else:
            route.continue_()

    page.route("**/api/fitness", reply)
    assert page.request.put(f"{url}/api/navigation", data={"pageId": "home"}).ok
    page.goto(url)
    expect_active(page, "Home")
    main = page.get_by_role("main")
    nav = dashboard_navigation(page)
    summary = main.get_by_role("region", name="Fitness summary")
    modules = main.get_by_role("navigation", name="Modules")
    expect(summary.get_by_text("Loading fitness…")).to_be_visible()
    expect(modules.get_by_text("Window Signal", exact=True)).to_be_visible()
    expect(modules.get_by_role("region", name="Next event")).to_be_visible()
    expect(modules.get_by_text("No tasks yet.")).to_be_visible()
    stage = "available"
    for route in pending:
        route.fulfill(json=snapshot)
    expect(summary.get_by_text("72.5 kg weekly average", exact=False)).to_be_in_viewport(ratio=1)
    expect(summary.get_by_text("2 recorded sessions", exact=False)).to_be_in_viewport(ratio=1)
    expect(summary.get_by_text("Synthetic fitness data", exact=True)).to_be_visible()
    expect_controls_fit(page, nav, modules)
    expect_rail_layout(nav)
    modules.get_by_role("button", name="Fitness", exact=True).tap()
    expect_active(page, "Fitness")

    tabs = main.get_by_role("tablist", name="Fitness views")
    overview = tabs.get_by_role("tab", name="Overview")
    nutrition = tabs.get_by_role("tab", name="Nutrition")
    training = tabs.get_by_role("tab", name="Training")
    panel = main.get_by_role("tabpanel")
    weight = panel.get_by_role("img", name="Bodyweight history", exact=False)
    assert "74 kg" in weight.get_attribute("aria-label") and "72.5 kg" in weight.get_attribute("aria-label")
    expect(weight.locator(".fitness__point")).to_have_count(3)
    expect(weight.locator(".fitness__day")).to_have_count(7)
    expect(weight.locator(".fitness__axis")).to_contain_text("74 kg")
    expect(panel.get_by_text("72.5 kg", exact=True)).to_be_visible()
    expect(panel).to_have_css("animation-name", "none")

    def check_layout(*items):
        expect_controls_fit(page, tabs, nav)
        expect_rail_layout(nav)
        assert main.evaluate("(node) => node.scrollWidth === node.clientWidth")
        for item in items:
            expect(item).to_be_in_viewport(ratio=1)
            assert item.bounding_box()["y"] + item.bounding_box()["height"] <= nav.bounding_box()["y"]

    check_layout(weight, panel.get_by_text("Fixture strength", exact=True))
    for palette in ("paper", "carbon", "midnight"):
        nav.evaluate("(element, palette) => element.parentNode.dataset.theme = palette", palette)
        expect_contrast(weight.locator(".fitness__axis"), "color", 4.5)
        expect_contrast(weight.locator(".fitness__point").first, "backgroundColor", 3, outside=True)
        expect_contrast(overview, "color", 4.5)

    def swipe(target, *, dx=-100, cancel=None):
        box = target.bounding_box()
        pointer_drag(target, box["x"] + box["width"] / 2, box["y"] + box["height"] / 2,
                     dx, pointer_type="touch", cancel=cancel)

    swipe(overview)
    expect(overview).to_have_attribute("aria-selected", "true")
    swipe(weight, cancel="pointercancel")
    expect(overview).to_have_attribute("aria-selected", "true")
    swipe(weight)
    expect(nutrition).to_have_attribute("aria-selected", "true")
    energy = panel.get_by_role("img", name="Recorded energy", exact=False)
    expect(energy.locator(".fitness__bar")).to_have_count(2)
    expect(energy.locator(".fitness__axis")).to_contain_text("0 kcal")
    expect(panel.get_by_text("52 g", exact=True)).to_be_visible()
    check_layout(energy, panel.get_by_text("Carbohydrates", exact=True))
    nutrition.focus()
    page.keyboard.press("ArrowRight")
    expect(training).to_be_focused()
    expect(training).to_have_css("outline-style", "solid")
    expect(training).to_have_attribute("aria-selected", "true")
    check_layout(panel.get_by_role("list"), panel.get_by_text("2 sessions", exact=True))

    simulator = page.get_by_role("region", name="Hardware simulator")

    def press(label, destination):
        simulator.get_by_role("button", name=label, exact=True).click()
        expect_active(page, destination)

    press("Button 3", "Productivity")
    stage = "long"
    press("Button 2", "Fitness")
    expect(training).to_have_attribute("aria-selected", "true")
    sessions = panel.get_by_role("region", name="Recorded training sessions")
    expect(sessions.get_by_text(long_name, exact=True)).to_be_visible()
    training.focus()
    page.keyboard.press("Tab")
    expect(panel).to_be_focused()
    page.keyboard.press("Tab")
    expect(sessions).to_be_focused()
    expect(sessions).to_have_css("outline-style", "solid")
    check_layout(sessions)
    assert sessions.evaluate("(node) => node.scrollWidth === node.clientWidth")
    press("Button 2", "Device Settings")
    stage = "offline"
    press("Button 3", "Fitness")
    expect(panel.get_by_text("Fitness unavailable.")).to_be_visible()
    last_loaded = panel.locator("p time").get_attribute("datetime")
    assert last_loaded and "T" in last_loaded
    expect(sessions.get_by_text(long_name, exact=True)).to_be_visible()

    retry = panel.get_by_role("button", name="Retry")
    swipe(retry, dx=100)
    expect(training).to_have_attribute("aria-selected", "true")
    stage = "error"
    retry.tap()
    expect(panel.get_by_text("Could not load fitness.")).to_be_visible()
    expect(panel.locator("p time")).to_have_attribute("datetime", last_loaded)
    stage = "invalid"
    retry.tap()
    expect(panel.get_by_text("Fitness fixture contains no valid records.")).to_be_visible()
    expect(sessions).to_have_count(0)

    touch_page(page, "Device Settings")
    stage = "empty"
    touch_page(page, "Home")
    expect(summary.get_by_text("No fitness records.")).to_be_visible()
    expect(modules.get_by_text("Window Signal", exact=True)).to_be_visible()
    touch_page(page, "Device Settings")
    stage = "available"
    touch_page(page, "Fitness")
    expect(training).to_have_attribute("aria-selected", "true")
    expect(sessions.get_by_text("Fixture strength")).to_be_visible()
    expect(main.get_by_text(private_detail)).to_have_count(0)
    assert all(private_detail not in entry and "Fixture strength" not in entry and long_name not in entry
               for entry in console)
    press("Button 1", "Home")
    expect(summary.get_by_text("72.5 kg weekly average", exact=False)).to_be_visible()
