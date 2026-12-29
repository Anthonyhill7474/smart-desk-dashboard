"""Calendar presentation and simulator checks with synthetic data."""

from playwright.sync_api import expect

from dashboard_scenarios import dashboard_navigation, expect_active, expect_controls_fit, touch_page
from design_tokens_scenarios import expect_contrast
from subview_scenarios import pointer_drag


def verify_calendar(page, url):
    page.clock.install(time=1798412400000)
    page.emulate_media(reduced_motion="reduce")
    actual = page.request.get(f"{url}/api/calendar")
    assert actual.ok
    assert actual.headers["cache-control"] == "no-store"
    expect_title = "Sample daily check-in"
    assert any(event["title"] == expect_title for event in actual.json()["today"])

    all_day = {
        "id": "workshop", "seriesId": None, "kind": "allDay", "title": "Fixture workshop",
        "startDate": "2026-12-27", "endDateExclusive": "2026-12-29",
    }

    def check_in(day, **overrides):
        return {
            "id": f"check-in-{day}", "seriesId": "check-in", "kind": "timed", "title": "Fixture check-in",
            "start": f"2026-12-{day}T13:00:00+11:00", "end": f"2026-12-{day}T13:30:00+11:00",
            "eventTimeZone": "Asia/Tokyo", **overrides,
        }

    long_title = "Fixture " + "longword" * 40
    long_event = check_in("28", id="long-event", title=long_title, start="2026-12-28T13:10:00+11:00")
    extra = [check_in("28", id=f"extra-{i}", title=f"Fixture event {i}",
                      start=f"2026-12-28T13:{11 + i:02d}:00+11:00") for i in range(12)]
    today = [all_day, check_in("28"), long_event, *extra]
    upcoming = [check_in("28"), long_event, *extra, check_in("29"), check_in("30")]
    snapshot = {
        "date": "2026-12-28", "endDateExclusive": "2027-01-04",
        "displayTimeZone": "Australia/Melbourne", "status": "available",
        "today": today, "upcoming": upcoming,
    }
    status = "available"
    initial_fetch = []
    writes = []

    def calendar_reply(route):
        if not initial_fetch:
            initial_fetch.append(route)
            return
        if route.request.method != "GET":
            writes.append(route.request.method)
        if status == "error":
            route.fulfill(status=500, json={"detail": "Synthetic private details"})
        elif status == "offline":
            route.abort("internetdisconnected")
        elif status == "available":
            route.fulfill(json=snapshot)
        else:
            route.fulfill(json={**snapshot, "status": status, "today": [], "upcoming": []})

    page.route("**/api/calendar", calendar_reply)
    response = page.request.put(f"{url}/api/navigation", data={"pageId": "home"})
    assert response.ok
    page.goto(url)
    expect_active(page, "Home")
    main = page.get_by_role("main")
    summary = main.get_by_role("region", name="Next event")
    expect(summary.get_by_text("Loading calendar…")).to_be_visible()
    assert initial_fetch
    initial_fetch[0].fulfill(json=snapshot)
    expect(summary.get_by_text("Fixture check-in", exact=True)).to_be_visible()
    expect(summary.get_by_text("13:00")).to_be_visible()
    expect(main.get_by_role("navigation", name="Modules").get_by_role("button", name="Spotify")).to_be_visible()

    touch_page(page, "Calendar")
    tabs = main.get_by_role("tablist", name="Calendar views")
    day_tab = tabs.get_by_role("tab", name="Day")
    week_tab = tabs.get_by_role("tab", name="Week")
    day = main.get_by_role("region", name="Day agenda")
    week = main.get_by_role("region", name="Week overview")
    expect(day_tab).to_have_attribute("aria-selected", "true")
    expect(day.get_by_text("Fixture workshop")).to_be_visible()
    expect(day.get_by_text("All day", exact=True)).to_be_visible()
    expect(day.get_by_text("13:00 – 13:30", exact=True)).to_be_visible()
    expect(day.get_by_text(long_title)).to_be_visible()
    assert day.evaluate("(el) => el.scrollWidth === el.clientWidth")
    expect_controls_fit(page, tabs)
    expect_contrast(day.get_by_text("Fixture workshop"), "color", 4.5)
    expect_contrast(day.get_by_text("All day", exact=True), "color", 4.5)

    def scroll_top(region):
        return region.evaluate("(el) => el.scrollTop")

    simulator = page.get_by_role("region", name="Hardware simulator")

    def press(label):
        simulator.get_by_role("button", name=label, exact=True).click()

    def verify_encoder(region):
        page.evaluate("window.scrollTo(0, 0)")
        first = scroll_top(region)
        assert region.evaluate("(el) => el.scrollHeight - el.clientHeight - el.scrollTop") >= 72
        expect(main.get_by_text("Hardware: available", exact=True)).to_be_visible()
        for label, target in (("Rotate clockwise", first + 72), ("Rotate counter-clockwise", first)):
            with page.expect_response("**/api/simulator/encoder") as response:
                press(label)
            assert response.value.status == 204
            expect(region).to_have_js_property("scrollTop", target)
        page.evaluate("window.scrollTo(0, 0)")

    verify_encoder(day)
    day_tab.focus()
    day_tab.press("ArrowRight")
    expect(week_tab).to_be_focused()
    expect(week_tab).to_have_css("outline-style", "solid")
    expect(main.get_by_role("tabpanel")).to_have_css("animation-name", "none")
    expect(week.get_by_text("Fixture check-in", exact=True)).to_have_count(3)
    expect(week.get_by_text("Fixture workshop", exact=True)).to_have_count(1)
    week_buttons = week.get_by_role("button")
    expect(week_buttons).to_have_count(7)
    expect_controls_fit(page, tabs, week)
    assert week.evaluate("(el) => el.scrollWidth === el.clientWidth")
    assert week.bounding_box()["y"] + week.bounding_box()["height"] <= dashboard_navigation(page).bounding_box()["y"]
    verify_encoder(week)

    week_buttons.nth(1).focus()
    week_buttons.nth(1).press("Enter")
    expect(day).to_be_focused()
    expect(day.get_by_text("Fixture check-in", exact=True)).to_be_visible()
    expect(day.get_by_text("Fixture workshop", exact=True)).to_have_count(0)

    target = day.get_by_text("Fixture check-in", exact=True)
    rect = target.bounding_box()
    x, y = rect["x"] + 20, rect["y"] + 10
    pointer_drag(target, x, y, -35, 105)
    expect(day_tab).to_have_attribute("aria-selected", "true")
    pointer_drag(target, x, y, -120, cancel="pointercancel")
    expect(day_tab).to_have_attribute("aria-selected", "true")
    pointer_drag(target, x, y, -120)
    expect(week_tab).to_have_attribute("aria-selected", "true")
    button = week_buttons.nth(2)
    rect = button.bounding_box()
    pointer_drag(button, rect["x"] + 20, rect["y"] + 10, 125)
    expect(week_tab).to_have_attribute("aria-selected", "true")

    press("Button 2")
    expect_active(page, "Productivity")
    press("Button 3")
    expect_active(page, "Calendar")
    expect(week_tab).to_have_attribute("aria-selected", "true")
    press("Button 1")
    expect_active(page, "Home")

    status = "offline"
    page.clock.fast_forward(61_000)
    expect(summary.get_by_text("Calendar data is stale.", exact=False)).to_be_visible()
    expect(summary.locator("time[datetime]")).to_have_count(1)
    expect(summary.get_by_text("Calendar unavailable.", exact=True)).to_be_visible()
    expect(summary.get_by_text("Fixture check-in", exact=True)).to_be_visible()
    touch_page(page, "Calendar")
    expect(week.get_by_text("Fixture check-in", exact=True)).to_have_count(3)
    expect(main.get_by_text("Calendar data is stale.", exact=False)).to_be_visible()
    status = "error"
    main.get_by_role("button", name="Retry", exact=True).tap()
    expect(main.get_by_text("Could not load the calendar.")).to_be_visible()
    expect(main.get_by_text("Synthetic private details")).to_have_count(0)

    status = "empty"
    main.get_by_role("button", name="Retry", exact=True).tap()
    expect(week.get_by_text("No events", exact=True)).to_have_count(7)
    expect(main.get_by_text("Calendar data is stale.", exact=False)).to_have_count(0)
    day_tab.tap()
    expect(day.get_by_text("No events on this day.")).to_be_visible()
    touch_page(page, "Home")
    expect(summary.get_by_text("No upcoming events in the next seven days.")).to_be_visible()
    assert not writes
