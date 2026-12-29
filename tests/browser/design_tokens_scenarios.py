"""Exercise palette roles against synthetic dashboard data at 1024 × 600."""

import re
from urllib.parse import urlsplit

from playwright.sync_api import expect


PALETTES = {
    "carbon": "rgb(16, 19, 19)",
    "paper": "rgb(245, 243, 235)",
    "midnight": "rgb(17, 23, 35)",
}
SETTINGS_LABEL = "Device Settings for " + "DemonstrationDeskWithAnUnbrokenLabel" * 3
TRACK_TITLE = "DemonstrationTrackWithAnUnbrokenTitle" * 3
TASK_TITLE = "DemonstrationTaskWithAnUnbrokenTitle" * 3


def luminance(css_color):
    channels = [int(value) / 255 for value in re.findall(r"\d+", css_color)[:3]]
    linear = [value / 12.92 if value <= 0.04045 else ((value + 0.055) / 1.055) ** 2.4 for value in channels]
    return sum(channel * weight for channel, weight in zip(linear, (0.2126, 0.7152, 0.0722)))


def expect_contrast(locator, foreground, minimum, *, outside=False):
    colors = locator.evaluate("""(element, {foreground, outside}) => {
        let surface = outside ? element.parentElement : element;
        while (getComputedStyle(surface).backgroundColor === 'rgba(0, 0, 0, 0)') {
            surface = surface.parentElement;
        }
        return [getComputedStyle(element)[foreground], getComputedStyle(surface).backgroundColor];
    }""", {"foreground": foreground, "outside": outside})
    high, low = sorted(map(luminance, colors), reverse=True)
    ratio = (high + 0.05) / (low + 0.05)
    assert ratio >= minimum, f"{foreground} contrast {ratio:.2f} below {minimum} for {locator}"


def expect_controls_accessible(dashboard):
    assert dashboard.evaluate("""shell => shell.clientWidth === 1024 && shell.clientHeight === 600
        && [shell, ...shell.querySelectorAll('main, nav, .local-tasks__list')].every(
            region => region.scrollWidth <= region.clientWidth)
        && document.documentElement.scrollHeight === 600
        && document.documentElement.scrollWidth === 1024""")
    for control in dashboard.locator("button, input, select, a[href]").all():
        control.scroll_into_view_if_needed()
        expect(control).to_be_in_viewport(ratio=0.99)
        assert control.evaluate("""element => {
            const {width, height, x, y} = element.getBoundingClientRect();
            const hit = document.elementFromPoint(x + width / 2, y + height / 2);
            return width >= 48 && height >= 48 && element.contains(hit);
        }"""), f"Touch target is too small or obscured: {control}"
        expect_contrast(control, "color", 4.5)
        if control.is_enabled() and control.evaluate("element => element.matches('button, input, select')"):
            expect_contrast(control, "borderTopColor", 3, outside=True)


def expect_rail_layout(nav):
    assert nav.evaluate("""rail => {
        const bounds = rail.getBoundingClientRect();
        const main = rail.parentElement.querySelector('main').getBoundingClientRect();
        if (main.bottom > bounds.top || bounds.bottom !== innerHeight ||
            rail.scrollHeight > rail.clientHeight || rail.scrollWidth > rail.clientWidth) return false;
        return Array.from(rail.querySelectorAll('button')).every(button => {
            const box = button.getBoundingClientRect();
            const text = document.createRange();
            text.selectNodeContents(button.firstElementChild);
            return Array.from(text.getClientRects()).every(line =>
                line.left >= box.left && line.right <= box.right &&
                line.top >= box.top && line.bottom <= box.bottom);
        });
    }"""), "The app rail overlaps the page or clips a label"
    expect(nav.locator('[aria-current="page"]')).to_have_count(1)


def verify_design_tokens(page, url):
    pages = [
        {"id": "home", "label": "Home"},
        {"id": "spotify", "label": "Spotify"},
        {"id": "unregistered", "label": "Unregistered"},
        {"id": "productivity", "label": "Productivity"},
        {"id": "device-settings", "label": SETTINGS_LABEL},
    ]
    active = "home"
    stage = "initial"
    pending_health = []
    navigation_requests = 0
    reject_selection = False
    playback_requests = 0
    timer_requests = 0
    appearance = {
        "mode": "fixed", "fixedPalette": "carbon",
        "dayPalette": "paper", "dayStart": "07:00", "nightPalette": "carbon", "nightStart": "21:00",
    }
    integrations_status = "disconnected"
    playback = {
        "track": {
            "title": TRACK_TITLE, "artist": "Demo artist", "album": "Demo album",
            "artworkUrl": None, "durationMs": 600_000,
            "spotifyUrl": "https://open.spotify.com/track/" + "0" * 22,
        },
        "progressMs": 40_000, "isPlaying": True, "volume": 55,
        "device": "Desk speaker", "isSpotify": True, "canChangeVolume": True,
    }
    focus_timer = {"sessionId": 3, "status": "Paused", "remainingMs": 643_000, "durationSeconds": 900}
    tasks = [{"id": "demo-task", "title": TASK_TITLE, "isCompleted": True}]

    def serve_fixture(route):
        nonlocal active, navigation_requests, playback_requests, timer_requests
        path = urlsplit(route.request.url).path
        if path == "/api/settings/preferences":
            route.fulfill(json={"timeZone": "Australia/Melbourne", "appearance": appearance})
        elif path == "/api/navigation":
            navigation_requests += 1
            if route.request.method == "PUT":
                if reject_selection:
                    route.fulfill(status=503)
                    return
                active = route.request.post_data_json["pageId"]
            route.fulfill(json={"activePageId": active, "pages": pages})
        elif path == "/api/health" and stage == "initial":
            pending_health.append(route)
        elif path == "/api/playback" and stage == "initial":
            route.fulfill(json={**playback, "track": None, "progressMs": 0, "isPlaying": False})
        elif path == "/api/playback":
            playback_requests += 1
            route.fulfill(json=playback)
        elif path == "/api/focus-timer":
            timer_requests += 1
            if focus_timer["status"] == "Running":
                focus_timer["remainingMs"] -= 1000
            route.fulfill(json=focus_timer)
        elif path == "/api/focus-timer/resume":
            focus_timer["status"] = "Running"
            route.fulfill(json=focus_timer)
        elif path == "/api/tasks":
            route.fulfill(json=[] if stage == "initial" else tasks)
        elif path == "/api/settings":
            route.fulfill(json={"hardwareProvider": "simulated", "isHardwareAvailable": False})
        elif path == "/api/settings/integrations":
            route.fulfill(json={"spotify": integrations_status})
        elif path == "/api/playback/devices":
            route.fulfill(json=[
                {"id": "fixture-speaker", "name": "Portable speaker " * 12, "isActive": False, "isSelectable": True},
            ])
        else:
            route.fulfill(status=404)

    def refresh_preferences():
        with page.expect_response("**/api/settings/preferences"):
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")

    def apply_palette(palette):
        scroll_top = main.evaluate("element => element.scrollTop")
        appearance.update(mode="fixed", fixedPalette=palette)
        refresh_preferences()
        expect(dashboard).to_have_css("background-color", PALETTES[palette])
        assert main.evaluate("element => element.scrollTop") == scroll_top

    def open_page(label):
        control = nav.get_by_role("button", name=label, exact=True)
        control.tap()
        expect(control).to_have_attribute("aria-current", "page")

    page.emulate_media(reduced_motion="reduce")
    page.clock.set_fixed_time("2026-06-02T10:59:59Z")  # 20:59:59 in Melbourne
    page.route("**/api/**", serve_fixture)
    # Closing inside the route handler hangs Playwright's sync client.
    sockets = []
    page.route_web_socket("**/api/dashboard/updates", lambda socket: sockets.append(socket))
    with page.expect_request(lambda request: request.url.endswith("/api/health")):
        page.goto(url, wait_until="domcontentloaded")
    dashboard = page.locator(".dashboard")
    nav = dashboard.get_by_role("navigation", name="Dashboard", exact=True)
    main = dashboard.get_by_role("main")
    expect(dashboard).to_have_attribute("data-theme", "carbon")
    expect(main.get_by_text("Checking backend health…", exact=True)).to_be_visible()
    expect(main.get_by_text("No track is playing.", exact=True)).to_be_visible()
    expect(main.get_by_text("No tasks yet.", exact=True)).to_be_visible()
    assert sockets, "The dashboard did not open its update socket."
    sockets[-1].close(code=1012)
    expect(main.get_by_text("Dashboard updates interrupted. Reconnecting…", exact=True)).to_be_visible()
    # StrictMode on the dev server: one aborted health request, then the live one.
    assert len(pending_health) == 2, len(pending_health)
    home = nav.get_by_role("button", name="Home", exact=True)
    expect(nav.get_by_role("button")).to_have_text(["Home", "Spotify", "Productivity", SETTINGS_LABEL])
    page.keyboard.press("Tab")
    expect(home).to_be_focused()
    for palette in PALETTES:
        apply_palette(palette)
        expect(home).to_be_focused()
        expect(home).to_have_css("outline-style", "solid")
        expect_contrast(home, "outlineColor", 3, outside=True)
        expect_contrast(main.locator(".home__time"), "color", 3)
        expect_contrast(main.locator(".home__date"), "color", 4.5)
        expect_controls_accessible(dashboard)
        expect_rail_layout(nav)
    pending_health.pop().fulfill(status=503)
    expect(main.get_by_text("Backend health unavailable.", exact=True)).to_be_visible()
    expect_contrast(main.get_by_text("Backend health unavailable.", exact=True), "color", 4.5)
    expect_controls_accessible(dashboard)

    stage = "normal"
    reject_selection = True
    nav.get_by_role("button", name="Spotify", exact=True).tap()
    expect(main.get_by_text("Dashboard navigation unavailable.", exact=True)).to_be_visible()
    expect(home).to_have_attribute("aria-current", "page")
    expect_rail_layout(nav)
    reject_selection = False

    home.focus()
    for label in ["Spotify", "Productivity", SETTINGS_LABEL]:
        page.keyboard.press("Tab")
        expect(nav.get_by_role("button", name=label, exact=True)).to_be_focused()
    page.keyboard.press("Enter")
    expect(nav.get_by_role("button", name=SETTINGS_LABEL, exact=True)).to_have_attribute("aria-current", "page")
    expect(nav.get_by_role("button", name=SETTINGS_LABEL, exact=True)).to_be_focused()
    hardware = main.get_by_role("status", name="Hardware connection")
    integration = main.get_by_role("status", name="Spotify")
    expect(hardware).to_have_text("Unknown")
    expect(integration).to_have_text("Disconnected")
    expect_contrast(integration, "color", 4.5)
    integrations_status = "stale"
    main.get_by_role("button", name="Refresh integration status").tap()
    expect(integration).to_have_text("Stale")
    for palette in PALETTES:
        apply_palette(palette)
        expect_contrast(hardware, "color", 4.5)
        expect_contrast(integration, "color", 4.5)
        expect_controls_accessible(dashboard)
        expect_rail_layout(nav)
        assert nav.evaluate("rail => rail.getAnimations({subtree: true}).length === 0")

    open_page("Spotify")
    expect(main.get_by_role("heading", name=TRACK_TITLE, exact=True)).to_be_visible()
    playing = main.get_by_role("tab", name="Playing")
    devices = main.get_by_role("tab", name="Devices")
    devices.tap()
    device = main.get_by_label("Playback device", exact=True)
    device.select_option("fixture-speaker")
    for palette in PALETTES:
        apply_palette(palette)
        expect_controls_accessible(dashboard)
        expect(device).to_have_value("fixture-speaker")
        expect(devices).to_have_attribute("aria-selected", "true")
        expect(main.get_by_role("tabpanel", name="Devices")).to_have_css("animation-name", "none")

    playing.tap()
    progress = main.get_by_role("progressbar")
    progress_mark = progress.evaluate("""node => {
        node.dataset.fixture = 'mounted';
        return node.value;
    }""")
    reads = (navigation_requests, playback_requests)

    for palette in PALETTES:
        apply_palette(palette)
        expect_controls_accessible(dashboard)
        expect(playing).to_have_attribute("aria-selected", "true")
        expect(main.get_by_role("button", name="Pause", exact=True)).to_be_enabled()
        expect(progress).to_have_attribute("data-fixture", "mounted")
        expect_contrast(progress, "borderTopColor", 3, outside=True)
        expect_contrast(main.get_by_role("heading", name=TRACK_TITLE, exact=True), "color", 4.5)

    appearance.update(mode="automatic")
    refresh_preferences()
    expect(dashboard).to_have_css("background-color", PALETTES["paper"])
    page.clock.set_fixed_time("2026-06-02T11:00:00Z")
    expect(dashboard).to_have_css("background-color", PALETTES["carbon"])
    expect(playing).to_have_attribute("aria-selected", "true")
    expect(main.get_by_role("button", name="Pause", exact=True)).to_be_enabled()
    expect(progress).to_have_attribute("data-fixture", "mounted")
    assert progress.evaluate("node => node.value") >= progress_mark
    assert (navigation_requests, playback_requests) == reads
    assert active == "spotify"
    expect(nav.get_by_role("button", name="Spotify", exact=True)).to_have_attribute("aria-current", "page")

    open_page("Productivity")
    expect(main.get_by_role("timer")).to_have_text("10:43")
    focus_tab = main.get_by_role("tab", name="Focus", exact=True)
    tasks_tab = main.get_by_role("tab", name="Tasks", exact=True)
    tasks_tab.tap()
    expect(main.get_by_text(TASK_TITLE, exact=True)).to_be_visible()
    draft = main.get_by_label("Task title", exact=True)
    draft.fill("Unsaved fixture draft")
    draft.press("Tab")
    add_task = main.get_by_role("button", name="Add task", exact=True)
    expect(add_task).to_be_focused()
    expect(add_task).to_have_css("outline-style", "solid")
    reads = (navigation_requests, timer_requests)
    for event, x in [("pointerdown", 120), ("pointermove", 20), ("pointerup", 20)]:
        draft.dispatch_event(event, {"pointerType": "touch", "pointerId": 1, "clientX": x, "bubbles": True})

    for palette in PALETTES:
        apply_palette(palette)
        expect_controls_accessible(dashboard)
        expect(draft).to_have_value("Unsaved fixture draft")
        expect_contrast(main.get_by_text("Completed", exact=True), "color", 4.5)
        assert main.evaluate("""element => element.getAnimations({subtree: true}).length === 0""")

    assert (navigation_requests, timer_requests) == reads
    assert active == "productivity"
    expect(nav.get_by_role("button", name="Productivity", exact=True)).to_have_attribute("aria-current", "page")

    focus_tab.tap()
    expect(main.get_by_role("timer")).to_have_text("10:43")
    expect(main.get_by_role("button", name="Resume", exact=True)).to_be_enabled()
    main.get_by_role("button", name="Resume", exact=True).tap()
    expect(main.get_by_role("button", name="Pause", exact=True)).to_be_enabled()
    timer = main.get_by_role("timer")
    timer.evaluate("node => { node.dataset.fixture = 'mounted'; }")
    appearance.update(mode="automatic")
    refresh_preferences()
    expect(dashboard).to_have_css("background-color", PALETTES["carbon"])
    page.clock.set_fixed_time("2026-06-02T21:00:00Z")  # 07:00 the next morning
    expect(dashboard).to_have_css("background-color", PALETTES["paper"])
    expect(timer).to_have_attribute("data-fixture", "mounted")
    expect(timer).not_to_have_text("10:43")
    expect(main.get_by_role("button", name="Pause", exact=True)).to_be_enabled()
    tasks_tab.tap()
    expect(draft).to_have_value("Unsaved fixture draft")
    expect(nav.get_by_role("button", name="Productivity", exact=True)).to_have_attribute("aria-current", "page")
    assert navigation_requests == reads[0]
    assert main.evaluate("element => element.getAnimations({subtree: true}).length === 0")
