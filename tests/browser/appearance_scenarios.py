"""Exercise appearance controls against synthetic local preferences."""

from datetime import datetime, timezone

from playwright.sync_api import expect

from subview_scenarios import pointer_drag


PREFERENCES = "/api/settings/preferences"
APPEARANCE = PREFERENCES + "/appearance"
DEFAULT = {
    "mode": "automatic", "fixedPalette": "carbon",
    "dayPalette": "paper", "dayStart": "07:00",
    "nightPalette": "carbon", "nightStart": "21:00",
}
APPLIED = {**DEFAULT, "dayPalette": "midnight", "dayStart": "06:30",
           "nightPalette": "paper", "nightStart": "20:15"}


def open_display(page):
    nav = page.get_by_role("navigation", name="Dashboard", exact=True)
    nav.get_by_role("button", name="Device Settings", exact=True).tap()
    page.get_by_role("tab", name="Display", exact=True).tap()
    return page.get_by_role("tabpanel", name="Display", exact=True)


def set_clock(page, hour, minute):
    page.clock.set_fixed_time(datetime(2026, 6, 2, hour, minute, tzinfo=timezone.utc))


def verify_appearance(page, url):
    initial = {"location": "Example City", "timeZone": "UTC",
               "enabledModules": ["spotify", "productivity"], "appearance": DEFAULT}
    assert page.request.put(url + PREFERENCES, data=initial).ok

    def stored():
        response = page.request.get(url + PREFERENCES)
        assert response.ok
        return response.json()

    set_clock(page, 6, 59)
    page.emulate_media(reduced_motion="reduce")
    page.goto(url)
    nav = page.get_by_role("navigation", name="Dashboard", exact=True)
    dashboard = page.locator(".dashboard")
    nav.get_by_role("button", name="Spotify", exact=True).tap()
    page.get_by_role("tab", name="Devices", exact=True).tap()
    nav.get_by_role("button", name="Device Settings", exact=True).tap()
    services = page.get_by_role("tab", name="Services", exact=True)
    display = page.get_by_role("tab", name="Display", exact=True)
    services.focus()
    page.keyboard.press("ArrowRight")
    expect(display).to_be_focused()
    expect(display).to_have_attribute("aria-selected", "true")
    expect(display).to_have_css("outline-style", "solid")

    panel = page.get_by_role("tabpanel", name="Display", exact=True)
    expect(panel).to_have_css("animation-name", "none")
    expect(dashboard).to_have_attribute("data-theme", "carbon")
    apply = panel.get_by_role("button", name="Apply", exact=True)
    cancel = panel.get_by_role("button", name="Cancel", exact=True)
    day_start = panel.get_by_label("Daytime start")
    night_start = panel.get_by_label("Nighttime start")
    expect(apply).to_be_visible()

    for control in panel.locator("button, input, select").all() + [display, services]:
        expect(control).to_be_in_viewport(ratio=0.99)
        box = control.bounding_box()
        assert box["width"] >= 48 and box["height"] >= 48
        rail = nav.bounding_box()
        assert 0 <= box["x"] and box["x"] + box["width"] <= 1024
        assert 0 <= box["y"] and box["y"] + box["height"] <= rail["y"]

    pointer_drag(day_start, 730, 230, 90)
    expect(display).to_have_attribute("aria-selected", "true")
    paper = panel.get_by_role("button", name="Paper", exact=True)
    paper.focus()
    page.keyboard.press("Space")
    expect(paper).to_have_attribute("aria-pressed", "true")
    expect(dashboard).to_have_attribute("data-theme", "paper")
    expect(day_start).to_be_disabled()
    panel.get_by_role("button", name="Midnight", exact=True).tap()
    expect(dashboard).to_have_attribute("data-theme", "midnight")
    assert stored() == initial

    set_clock(page, 7, 0)
    cancel.tap()
    expect(dashboard).to_have_attribute("data-theme", "paper")
    expect(panel.get_by_role("button", name="Automatic")).to_have_attribute("aria-pressed", "true")
    expect(day_start).to_have_value("07:00")
    assert stored() == initial

    night_start.fill("07:00")
    expect(panel.get_by_role("alert")).to_have_text("Choose different start times, or use fixed mode.")
    expect(apply).to_be_disabled()
    assert stored() == initial
    cancel.tap()
    expect(night_start).to_have_value("21:00")

    panel.get_by_role("button", name="Carbon", exact=True).tap()
    page.route("**" + APPEARANCE, lambda route: route.fulfill(status=503))
    apply.tap()
    expect(panel.get_by_role("alert")).to_contain_text("Could not save appearance")
    expect(dashboard).to_have_attribute("data-theme", "carbon")
    assert stored() == initial
    page.unroute("**" + APPEARANCE)
    cancel.tap()
    expect(dashboard).to_have_attribute("data-theme", "paper")

    panel.get_by_label("Daytime palette").select_option("midnight")
    day_start.fill("06:30")
    panel.get_by_label("Nighttime palette").select_option("paper")
    night_start.fill("20:15")
    expect(dashboard).to_have_attribute("data-theme", "midnight")
    assert stored() == initial
    apply.tap()
    expect(panel.get_by_role("status")).to_contain_text("Appearance saved.")
    assert stored() == {**initial, "appearance": APPLIED}

    panel.get_by_role("button", name="Carbon", exact=True).tap()
    expect(dashboard).to_have_attribute("data-theme", "carbon")
    nav.get_by_role("button", name="Spotify", exact=True).tap()
    expect(page.get_by_role("tab", name="Devices", exact=True)).to_have_attribute("aria-selected", "true")
    expect(dashboard).to_have_attribute("data-theme", "midnight")

    page.route("**" + PREFERENCES, lambda route: route.fulfill(status=503))
    page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
    panel = open_display(page)
    expect(panel.get_by_text("Last read at", exact=False)).to_be_visible()
    expect(dashboard).to_have_attribute("data-theme", "midnight")

    # Check initial loading and unavailable storage without a cached schedule.
    reads = []
    fail_reads = False

    def defer_preferences(route):
        if fail_reads:
            route.fulfill(status=503)
        else:
            reads.append(route)

    page.unroute("**" + PREFERENCES)
    page.route("**" + PREFERENCES, defer_preferences)
    with page.expect_request("**" + PREFERENCES):
        page.reload(wait_until="domcontentloaded")
    panel = open_display(page)
    expect(panel.get_by_text("Loading appearance preferences…")).to_be_visible()
    fail_reads = True
    for route in reads:
        route.fulfill(status=503)
    expect(panel.get_by_text("Appearance preferences unavailable.", exact=True)).to_be_visible()
    expect(panel.get_by_role("button", name="Apply")).to_have_count(0)
    expect(nav.get_by_role("button", name="Home", exact=True)).to_be_in_viewport(ratio=0.99)

    page.unroute("**" + PREFERENCES)
    panel.get_by_role("button", name="Retry").tap()
    expect(dashboard).to_have_attribute("data-theme", "midnight")
    expect(panel.get_by_label("Nighttime start")).to_have_value("20:15")

    long_zone = "America/Argentina/ComodRivadavia"
    page.route("**" + PREFERENCES, lambda route: route.fulfill(
        json={**initial, "timeZone": long_zone, "appearance": APPLIED},
    ))
    page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
    expect(panel.get_by_text(long_zone, exact=False)).to_be_in_viewport(ratio=0.99)
    assert panel.evaluate("element => element.scrollWidth === element.clientWidth")


def verify_appearance_after_restart(page, url):
    set_clock(page, 20, 15)
    page.goto(url)
    expect(page.locator(".dashboard")).to_have_attribute("data-theme", "paper")
    panel = open_display(page)
    expect(panel.get_by_label("Daytime palette")).to_have_value("midnight")
    expect(panel.get_by_label("Daytime start")).to_have_value("06:30")
    expect(panel.get_by_label("Nighttime palette")).to_have_value("paper")
    expect(panel.get_by_label("Nighttime start")).to_have_value("20:15")
