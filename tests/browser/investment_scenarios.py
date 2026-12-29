"""Synthetic investment watchlist, instrument history and dashboard navigation."""

from copy import deepcopy

from playwright.sync_api import expect

from dashboard_scenarios import dashboard_navigation, expect_active, expect_controls_fit, touch_page
from design_tokens_scenarios import expect_contrast, expect_rail_layout
from subview_scenarios import pointer_drag


def verify_investments(page, url):
    page.emulate_media(reduced_motion="reduce")
    response = page.request.get(f"{url}/api/investments")
    assert response.ok and response.headers["cache-control"] == "no-store"
    snapshot = response.json()
    long_name = "SyntheticInstrumentWithAnUnbrokenName" * 5
    private_detail = "Synthetic configuration detail"
    stage = "loading"
    pending = []
    reads = []

    def reply(route):
        assert route.request.method == "GET"
        reads.append(stage)
        if stage == "loading":
            pending.append(route)
        elif stage == "offline":
            route.abort("internetdisconnected")
        elif stage == "error":
            route.fulfill(status=500, json={"detail": private_detail})
        elif stage == "empty":
            route.fulfill(json={**snapshot, "status": "empty", "instruments": []})
        elif stage == "invalid":
            route.fulfill(json={**snapshot, "status": "invalidConfiguration", "instruments": []})
        elif stage == "long":
            reading = deepcopy(snapshot)
            reading["instruments"][1]["name"] = long_name
            route.fulfill(json=reading)
        else:
            route.fulfill(json=snapshot)

    page.route("**/api/investments", reply)
    assert page.request.put(f"{url}/api/navigation", data={"pageId": "home"}).ok
    page.goto(url)
    expect_active(page, "Home")
    main = page.get_by_role("main")
    nav = dashboard_navigation(page)
    modules = main.get_by_role("navigation", name="Modules")
    summary = modules.get_by_role("region", name="Investment summary")
    expect(summary.get_by_text("Loading investments…")).to_be_visible()
    expect(modules.get_by_text("Window Signal", exact=True)).to_be_visible()
    expect(modules.get_by_text("No tasks yet.")).to_be_visible()
    stage = "available"
    for route in pending:
        route.fulfill(json=snapshot)
    expect(summary.get_by_text("Synthetic market data", exact=True)).to_be_in_viewport(ratio=1)
    expect(summary).to_contain_text("AUD 102.50")
    expect_controls_fit(page, nav, modules)
    modules.get_by_role("button", name="Investments", exact=True).tap()
    expect_active(page, "Investments")
    assert reads == ["loading"], reads

    tabs = main.get_by_role("tablist", name="Investments views")
    watchlist = tabs.get_by_role("tab", name="Watchlist")
    history = tabs.get_by_role("tab", name="History")
    panel = main.get_by_role("tabpanel")
    fund = panel.get_by_role("button", name="View SYNTHETF history")
    equity = panel.get_by_role("button", name="View SYNTHEQ history")
    fund_chart = panel.get_by_role("img", name="SYNTHETF closing price history", exact=False)
    expect(fund).to_contain_text("AUD +2.50 (+2.50%)")
    expect(equity).to_contain_text("USD -1.25 (-2.50%)")
    expect(panel.get_by_text("Open · Delayed 15 min", exact=False)).to_be_visible()
    expect(panel.get_by_text("Closed · No simulated delay", exact=False)).to_be_visible()
    chart_description = fund_chart.get_attribute("aria-label")
    assert "in AUD" in chart_description and "missing" in chart_description
    expect(fund_chart.locator("circle")).to_have_count(3)
    expect(fund_chart.locator("line")).to_have_count(1)
    expect(fund_chart.get_by_text("Gaps indicate missing quotes", exact=False)).to_be_visible()
    expect(panel).to_have_css("animation-name", "none")

    def check_layout(*items):
        expect_controls_fit(page, nav, tabs)
        expect_rail_layout(nav)
        assert main.evaluate("(node) => node.scrollWidth === node.clientWidth")
        for item in items:
            expect(item).to_be_in_viewport(ratio=1)
            box = item.bounding_box()
            assert box["y"] + box["height"] <= nav.bounding_box()["y"]

    check_layout(fund, equity, fund_chart)
    expect_controls_fit(page, panel.get_by_role("region", name="Market watchlist"))
    for palette in ("paper", "carbon", "midnight"):
        nav.evaluate("(element, palette) => element.parentNode.dataset.theme = palette", palette)
        expect_contrast(fund_chart.locator(".investments__axis"), "color", 4.5)
        expect_contrast(fund_chart.locator("svg"), "color", 3)
        expect_contrast(equity, "color", 4.5)
        expect_contrast(watchlist, "color", 4.5)

    def swipe(target, *, dx=-100, cancel=None):
        box = target.bounding_box()
        pointer_drag(target, box["x"] + box["width"] / 2, box["y"] + box["height"] / 2,
                     dx, pointer_type="touch", cancel=cancel)

    swipe(equity)
    expect(watchlist).to_have_attribute("aria-selected", "true")
    swipe(fund_chart, cancel="pointercancel")
    expect(watchlist).to_have_attribute("aria-selected", "true")
    swipe(fund_chart)
    expect(history).to_have_attribute("aria-selected", "true")
    expect(main.get_by_role("heading", name="SYNTHETF", exact=True)).to_be_visible()
    history.focus()
    page.keyboard.press("ArrowLeft")
    expect(watchlist).to_be_focused()
    expect(watchlist).to_have_css("outline-style", "solid")
    expect(watchlist).to_have_attribute("aria-selected", "true")
    equity.tap()
    expect(main.get_by_role("heading", name="SYNTHEQ", exact=True)).to_be_focused()
    detail = panel.get_by_role("region", name="Instrument detail")
    equity_chart = panel.get_by_role("img", name="SYNTHEQ closing price history", exact=False)
    expect(equity_chart.locator("circle")).to_have_count(4)
    expect(equity_chart.locator("line")).to_have_count(3)
    expect(detail.locator("dd").nth(2)).to_have_text("Closed")
    expect(detail.locator("dd").last).to_have_text("No simulated delay")
    expect(detail.locator("time")).to_have_attribute("datetime", snapshot["instruments"][1]["quote"]["quotedAt"])
    expect(panel.locator("button, input, select, form, a")).to_have_count(0)
    check_layout(detail, equity_chart)

    simulator = page.get_by_role("region", name="Hardware simulator")

    def press(label, destination):
        simulator.get_by_role("button", name=label, exact=True).click()
        expect_active(page, destination)

    press("Button 3", "Fitness")
    stage = "long"
    press("Button 2", "Investments")
    expect(history).to_have_attribute("aria-selected", "true")
    expect(detail.get_by_role("heading", name=long_name)).to_be_visible()
    check_layout(detail, equity_chart)
    press("Button 2", "Device Settings")
    stage = "offline"
    press("Button 3", "Investments")
    expect(panel.get_by_text("Investments unavailable.")).to_be_visible()
    stale = panel.get_by_text("Stale market data", exact=False)
    expect(stale.locator("time")).to_have_attribute("datetime", snapshot["asOf"])
    expect(equity_chart).to_be_visible()
    stage = "error"
    panel.get_by_role("button", name="Retry").tap()
    expect(panel.get_by_text("Could not load investments.")).to_be_visible()
    expect(stale.locator("time")).to_have_attribute("datetime", snapshot["asOf"])
    expect(main.get_by_text(private_detail)).to_have_count(0)
    stage = "invalid"
    panel.get_by_role("button", name="Retry").tap()
    expect(panel.get_by_text("The investment watchlist configuration is invalid.")).to_be_visible()
    expect(equity_chart).to_have_count(0)
    touch_page(page, "Device Settings")
    stage = "empty"
    press("Button 1", "Home")
    expect(summary.get_by_text("The investment watchlist is empty.")).to_be_visible()
    expect(modules.get_by_text("Window Signal", exact=True)).to_be_visible()
    touch_page(page, "Device Settings")
    stage = "available"
    touch_page(page, "Investments")
    expect(history).to_have_attribute("aria-selected", "true")
    expect(equity_chart).to_be_visible()
