"""Targeted browser checks for physical navigation and RGB diagnostics."""

import argparse

from playwright.sync_api import expect, sync_playwright


def verify_development(page, url):
    page.goto(url)
    nav = page.get_by_role("navigation", name="Dashboard")
    simulator = page.get_by_role("region", name="Hardware simulator")
    mappings = simulator.get_by_role("list", name="Effective control mappings")
    rgb = simulator.get_by_role("group", name="RGB output")
    leds = rgb.locator(".simulator__led-state")

    def button(name):
        return simulator.get_by_role("button", name=name, exact=True)

    def active(name):
        expect(nav.get_by_role("button", name=name, exact=True)).to_have_attribute("aria-current", "page")

    def output(index, color):
        led = leds.nth(index - 1)
        expect(led).to_contain_text(color)
        if color.startswith("rgb("):
            expect(led.locator(".simulator__swatch")).to_have_css("background-color", color)

    def timer_action(name):
        page.get_by_role("main").get_by_role("button", name=name, exact=True).click()

    active("Home")
    expect(mappings.get_by_text("Button 2 · Next", exact=True)).to_be_visible()
    expect(mappings.get_by_text("Button 3 · Previous", exact=True)).to_be_visible()
    button("Button 2").click()
    active("Spotify")
    expect(mappings.get_by_text("Button 4 · Previous track", exact=True)).to_be_visible()
    expect(mappings.get_by_text("Button 5 · Next track", exact=True)).to_be_visible()
    button("Button 2").click()
    active("Calendar")
    button("Button 2").click()
    active("Weather")
    button("Button 2").click()
    active("Productivity")
    button("Button 3").click()
    active("Weather")
    button("Button 3").click()
    active("Calendar")
    button("Button 3").click()
    active("Spotify")
    button("Button 1").click()
    active("Home")
    nav.get_by_role("button", name="Productivity", exact=True).click()
    active("Productivity")

    output(3, "Off")
    timer_action("Start")
    output(3, "rgb(0, 96, 255)")
    button("Press encoder").click()
    output(3, "rgb(255, 160, 0)")
    timer_action("Reset")
    output(3, "Off")
    page.get_by_label("Duration (seconds)").fill("1")
    timer_action("Set duration")
    timer_action("Start")
    timer = page.get_by_role("region", name="Focus timer")
    expect(timer.get_by_role("status")).to_have_text("Focus session complete")
    output(3, "rgb(0, 255, 64)")

    colors = [("#123456", "rgb(18, 52, 86)"), ("#fa7234", "rgb(250, 114, 52)"), ("#008aef", "rgb(0, 138, 239)")]
    for index, (hex_color, display) in enumerate(colors, 1):
        rgb.get_by_label(f"LED {index} colour").fill(hex_color)
        button(f"Set LED {index}").click()

    for index, (_, display) in enumerate(colors, 1):
        output(index, display)
        expect(leds.nth(index - 1)).to_contain_text("Override")

    snapshot = page.request.get(f"{url}/api/simulator/leds")
    assert snapshot.ok
    assert snapshot.json() == [
        {"led": index, "color": {
            "red": int(color[1:3], 16), "green": int(color[3:5], 16), "blue": int(color[5:7], 16),
        }}
        for index, (color, _) in enumerate(colors, 1)
    ]

    button("Turn LED 2 off").click()
    output(1, colors[0][1])
    output(2, "Off")
    output(3, colors[2][1])
    button("Turn all LEDs off").click()
    for index in range(1, 4):
        output(index, "Off")

    timer_action("Reset")
    page.get_by_label("Duration (seconds)").fill("60")
    timer_action("Set duration")
    timer_action("Start")
    timer_action("Pause")
    output(3, "Off")
    button("Restore application lighting").click()
    output(1, "Off")
    output(2, "Off")
    output(3, "rgb(255, 160, 0)")
    expect(leds.nth(2)).not_to_contain_text("Override")
    timer_action("Reset")
    output(3, "Off")


def verify_production(page, url):
    root = page.goto(url)
    assert root.ok and root.header_value("content-type").startswith("text/html")
    index_html = root.body()
    expect(page.get_by_role("heading", name="Smart Desk Dashboard", exact=True)).to_be_visible()
    hub = url.replace("http://", "ws://", 1).replace("https://", "wss://", 1) + "/api/dashboard/updates"
    with page.expect_websocket(lambda socket: socket.url == hub):
        deep_link = page.goto(f"{url}/dashboard/verification-route")
    assert deep_link.ok and deep_link.body() == index_html
    expect(page.get_by_role("heading", name="Smart Desk Dashboard", exact=True)).to_be_visible()
    expect(page.get_by_text("Backend: healthy", exact=True)).to_be_visible()
    expect(page.get_by_text("Hardware: unavailable", exact=True)).to_be_visible()
    expect(page.get_by_role("region", name="Hardware simulator")).to_have_count(0)
    expect(page.locator(".dashboard--preview")).to_have_count(0)

    requests = [
        ("GET", "/unknown-production-route", None),
        ("POST", "/unknown-production-route", None),
        ("GET", "/simulator/buttons", None),
        ("POST", "/simulator/buttons", {"button": 1, "edge": "Pressed"}),
        ("POST", "/simulator/encoder", {"action": "Click"}),
        ("PUT", "/simulator/availability", {"isAvailable": True}),
        ("GET", "/simulator/leds", None),
        ("PUT", "/simulator/leds/1", {"red": 1, "green": 2, "blue": 3}),
        ("PUT", "/simulator/leds/all-off", None),
        ("DELETE", "/simulator/leds/overrides", None),
        ("POST", "/simulator/leds/updates/negotiate?negotiateVersion=1", None),
        ("GET", "/diagnostics/control-mappings", None),
        ("POST", "/diagnostics/hardware-events/negotiate?negotiateVersion=1", None),
    ]
    for method, path, data in requests:
        response = page.request.fetch(f"{url}/api{path}", method=method, data=data)
        assert response.status == 404, f"{method} {path} returned {response.status}"
        assert response.headers["content-type"].startswith("application/problem+json")

    missing_asset = page.request.get(f"{url}/assets/missing-production-script.js")
    assert missing_asset.status == 404

    nav = page.get_by_role("navigation", name="Dashboard", exact=True)
    expect(nav.get_by_role("button")).to_have_text(
        ["Home", "Spotify", "Calendar", "Weather", "Productivity", "Fitness", "Investments", "Device Settings"]
    )
    settings = nav.get_by_role("button", name="Device Settings", exact=True)
    with page.expect_response(lambda response: response.url == f"{url}/api/navigation"
                              and response.request.method == "PUT") as selection:
        settings.click()
    assert selection.value.ok
    expect(settings).to_have_attribute("aria-current", "page")
    expect(page.get_by_role("main").get_by_role("heading", name="Device Settings", exact=True)).to_be_visible()
    response = page.request.get(f"{url}/api/navigation")
    assert response.ok and response.json()["activePageId"] == "device-settings"
    # A change from outside the page must arrive through the live dashboard hub.
    response = page.request.put(f"{url}/api/navigation", data={"pageId": "home"})
    assert response.ok
    expect(nav.get_by_role("button", name="Home", exact=True)).to_have_attribute("aria-current", "page")
    expect(page.get_by_role("region", name="Hardware simulator")).to_have_count(0)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("development_url")
    parser.add_argument("production_url")
    parser.add_argument("--chrome", help="Path to a local Chrome or Chromium executable")
    args = parser.parse_args()

    with sync_playwright() as playwright:
        browser = playwright.chromium.launch(executable_path=args.chrome, chromium_sandbox=True)
        try:
            with browser.new_context(viewport={"width": 1024, "height": 600}) as context:
                verify_development(context.new_page(), args.development_url.rstrip("/"))
                print("PASS: Development navigation, focus lighting and RGB overrides", flush=True)
            with browser.new_context(viewport={"width": 1024, "height": 600}) as context:
                verify_production(context.new_page(), args.production_url.rstrip("/"))
                print("PASS: Production excludes RGB diagnostics UI and routes", flush=True)
        finally:
            browser.close()


if __name__ == "__main__":
    main()
