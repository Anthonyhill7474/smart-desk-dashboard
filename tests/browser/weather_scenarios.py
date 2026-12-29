"""Weather views and Home summary using only synthetic forecasts."""

from datetime import date, timedelta

from playwright.sync_api import expect

from dashboard_scenarios import expect_active, expect_controls_fit, touch_page
from design_tokens_scenarios import expect_contrast
from subview_scenarios import pointer_drag


def verify_weather(page, url):
    page.clock.install(time="2026-12-28T00:00:00Z")
    page.emulate_media(reduced_motion="reduce")
    response = page.request.get(f"{url}/api/weather")
    assert response.ok and response.headers["cache-control"] == "no-store"
    actual = response.json()
    assert actual["forecast"]["attribution"] == "Synthetic weather fixture"
    assert len(actual["forecast"]["hourly"]) == 24 and len(actual["forecast"]["daily"]) == 7

    updated = "2026-12-27T22:35:00Z"
    location = "Sample Melbourne"
    attribution = actual["forecast"]["attribution"]
    forecast = {
        "attribution": attribution,
        "current": {"observedAt": "2026-12-28T09:35:00+11:00", "temperatureCelsius": 24, "conditions": "Clear"},
        "hourly": [
            {"time": f"2026-12-28T{10 + i}:00:00+11:00", "temperatureCelsius": 24 + i,
             "conditions": "Clear", "precipitationProbabilityPercent": 15 + i}
            for i in range(6)
        ],
        "daily": [
            {"date": (date(2026, 12, 28) + timedelta(days=i)).isoformat(), "highCelsius": 28 - i,
             "lowCelsius": 17 - i, "conditions": "Showers" if i == 1 else "Clear",
             "precipitationProbabilityPercent": 70 if i == 1 else 20}
            for i in range(7)
        ],
    }
    empty = {**forecast, "current": None, "hourly": [], "daily": []}
    snapshot = {
        "status": "available", "location": {"name": location, "timeZone": "Australia/Melbourne"},
        "lastUpdatedAt": updated, "forecast": forecast,
    }
    unavailable = {"status": "unavailable", "location": None, "forecast": None, "lastUpdatedAt": None}
    stage = "loading"
    pending = []

    def reply(route):
        assert route.request.method == "GET"
        if stage == "loading":
            pending.append(route)
        elif stage == "unavailable":
            route.fulfill(json=unavailable)
        elif stage == "stale":
            route.fulfill(json={**snapshot, "status": "stale"})
        elif stage == "offline":
            route.abort("internetdisconnected")
        elif stage == "error":
            route.fulfill(status=500, json={"detail": "Synthetic error detail"})
        elif stage == "long":
            route.fulfill(json={**snapshot, "location": {**snapshot["location"], "name": "S" * 100},
                                "forecast": {**forecast, "current": {**forecast["current"], "conditions": "C" * 140}}})
        else:
            route.fulfill(json={**snapshot, "forecast": empty if stage == "empty" else forecast})

    page.route("**/api/weather", reply)
    assert page.request.put(f"{url}/api/navigation", data={"pageId": "home"}).ok
    page.goto(url)
    expect_active(page, "Home")
    main = page.get_by_role("main")
    summary = main.get_by_role("region", name="Weather summary")
    modules = main.get_by_role("navigation", name="Modules")
    simulator = page.get_by_role("region", name="Hardware simulator")

    def expect_other_home_summaries():
        expect(modules.get_by_text("Window Signal", exact=True)).to_be_visible()
        expect(modules.get_by_role("region", name="Next event")).to_be_visible()
        expect(modules.get_by_text("No tasks yet.")).to_be_visible()

    def press(label):
        simulator.get_by_role("button", name=label, exact=True).click()

    expect(summary.get_by_text("Loading weather…")).to_be_visible()
    expect_other_home_summaries()
    stage = "unavailable"
    pending.pop().fulfill(json=unavailable)
    expect(summary.get_by_text("Weather unavailable.")).to_be_visible()
    expect_other_home_summaries()
    stage = "empty"
    summary.get_by_role("button", name="Retry").tap()
    expect(summary.get_by_text("No current weather conditions.")).to_be_visible()
    expect_other_home_summaries()

    touch_page(page, "Device Settings")
    stage = "available"
    touch_page(page, "Home")
    expect(summary.get_by_text("24 °C")).to_be_visible()
    expect(summary.get_by_text(location, exact=False)).to_be_visible()
    expect(summary.get_by_text(attribution)).to_be_visible()
    modules.get_by_role("button", name="Weather", exact=True).tap()
    expect_active(page, "Weather")
    tabs = main.get_by_role("tablist", name="Weather views")
    today = tabs.get_by_role("tab", name="Today")
    week = tabs.get_by_role("tab", name="Week")
    panel = main.get_by_role("tabpanel", name="Today")
    expect(today).to_have_attribute("aria-selected", "true")
    expect(main.get_by_role("heading", name=location)).to_be_visible()
    expect(panel.get_by_role("region", name="Current conditions")).to_contain_text("High 28° · Low 17°")
    expect(panel.get_by_role("region", name="Current conditions")).to_contain_text("Rain today 20%")
    hourly = panel.get_by_role("region", name="Hourly forecast")
    expect(hourly.get_by_role("listitem")).to_have_count(6)
    expect(hourly.get_by_role("listitem").first).to_contain_text("10:00")
    expect(hourly.get_by_role("listitem").first).to_contain_text("Rain 15%")
    extended = panel.get_by_role("region", name="Extended forecast")
    expect(extended.get_by_role("listitem")).to_have_count(3)
    expect_controls_fit(page, tabs)
    expect_contrast(hourly.get_by_text("Rain 15%"), "color", 4.5)
    expect(panel).to_have_css("animation-name", "none")

    week.tap()
    daily = main.get_by_role("region", name="Daily forecast")
    expect(daily.get_by_role("listitem")).to_have_count(7)
    expect(daily.get_by_role("listitem").nth(1)).to_contain_text("Showers · Rain 70%")
    expect(daily.get_by_role("listitem").nth(1)).to_contain_text("High 27° · Low 16°")
    expect(daily.get_by_role("listitem").last).to_be_in_viewport(ratio=1)
    assert daily.bounding_box()["y"] + daily.bounding_box()["height"] <= main.bounding_box()["height"]
    expect(main.get_by_text(attribution)).to_be_in_viewport(ratio=1)
    week.focus()
    page.keyboard.press("ArrowLeft")
    expect(today).to_be_focused()
    expect(today).to_have_css("outline-style", "solid")
    expect(today).to_have_attribute("aria-selected", "true")

    target = hourly.get_by_text("Rain 15%")
    rect = target.bounding_box()
    x, y = rect["x"] + 10, rect["y"] + 6
    pointer_drag(target, x, y, -30, 100)
    expect(today).to_have_attribute("aria-selected", "true")
    pointer_drag(target, x, y, -100, cancel="pointercancel")
    expect(today).to_have_attribute("aria-selected", "true")
    pointer_drag(target, x, y, -100)
    expect(week).to_have_attribute("aria-selected", "true")

    expect(main.get_by_text("Hardware: available", exact=True)).to_be_visible()
    press("Rotate counter-clockwise")
    expect(today).to_have_attribute("aria-selected", "true")
    press("Rotate clockwise")
    expect(week).to_have_attribute("aria-selected", "true")
    press("Rotate clockwise")
    expect(week).to_have_attribute("aria-selected", "true")
    press("Button 2")
    expect_active(page, "Productivity")
    press("Button 3")
    expect_active(page, "Weather")
    expect(week).to_have_attribute("aria-selected", "true")
    press("Button 1")
    expect_active(page, "Home")

    stage = "stale"
    page.clock.fast_forward(61_000)
    expect(summary.get_by_text("Stale · Last updated", exact=False)).to_be_visible()
    expect(summary.locator("time")).to_have_attribute("datetime", updated)
    touch_page(page, "Weather")
    expect(week).to_have_attribute("aria-selected", "true")
    expect(main.locator(".weather__update time")).to_have_attribute("datetime", updated)
    expect(daily.get_by_role("listitem")).to_have_count(7)

    stage = "offline"
    main.get_by_role("button", name="Retry").tap()
    expect(main.get_by_text("Weather unavailable.")).to_be_visible()
    expect(main.locator(".weather__update time")).to_have_attribute("datetime", updated)
    stage = "error"
    main.get_by_role("button", name="Retry").tap()
    expect(main.get_by_text("Could not load weather.")).to_be_visible()
    expect(main.get_by_text("Synthetic error detail")).to_have_count(0)
    stage = "empty"
    main.get_by_role("button", name="Retry").tap()
    expect(daily.get_by_text("No daily forecast.")).to_be_visible()
    today.tap()
    expect(panel.get_by_text("No hourly forecast.")).to_be_visible()
    expect(panel.get_by_text("No current weather conditions.")).to_be_visible()
    expect(panel.get_by_text("No daily forecast.")).to_be_visible()

    stage = "long"
    page.clock.fast_forward(61_000)
    expect(main.get_by_role("heading", name="S" * 100)).to_be_visible()
    expect(panel.get_by_text("C" * 140)).to_be_visible()
    assert main.evaluate("(element) => element.scrollWidth === element.clientWidth")
    expect_controls_fit(page, tabs)
    expect(main.get_by_text("Stale · Last updated", exact=False)).to_have_count(0)
