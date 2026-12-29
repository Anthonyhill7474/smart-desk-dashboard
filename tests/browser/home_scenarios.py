"""Home reads independent synthetic summaries at the dashboard resolution."""

from urllib.parse import urlsplit

from playwright.sync_api import expect

from design_tokens_scenarios import PALETTES, expect_contrast, expect_controls_accessible, expect_rail_layout
from subview_scenarios import pointer_drag


def verify_home(page, url):
    pages = [
        {"id": "home", "label": "Home"},
        {"id": "spotify", "label": "Spotify"},
        {"id": "calendar", "label": "Calendar"},
        {"id": "weather", "label": "Weather"},
        {"id": "productivity", "label": "Productivity"},
    ]
    active = "home"
    selections = []
    palette = "carbon"
    track_title = "SyntheticTrackWithAnExtendedTitle" * 6
    playback = {
        "track": {"title": track_title, "artist": "Sample artist", "album": "Sample album",
                  "artworkUrl": None, "durationMs": 60_000},
        "progressMs": 0, "isPlaying": True, "volume": 50, "device": "Sample speaker",
    }
    playback_failed = False
    tasks_offline = False
    hold_focus = True
    pending_focus = []
    timer = {"sessionId": 1, "status": "Running", "remainingMs": 70_000, "durationSeconds": 120}
    updated = "2026-12-27T22:35:00Z"
    weather = {
        "status": "stale", "location": {"name": "Sample Melbourne", "timeZone": "Australia/Melbourne"},
        "lastUpdatedAt": updated,
        "forecast": {
            "attribution": "Synthetic weather fixture",
            "current": {"observedAt": updated, "temperatureCelsius": 24, "conditions": "Clear"},
            "hourly": [], "daily": [],
        },
    }

    def serve(route):
        nonlocal active
        path = urlsplit(route.request.url).path
        method = route.request.method
        if path == "/api/navigation":
            if method == "PUT":
                active = route.request.post_data_json["pageId"]
                selections.append(active)
            route.fulfill(json={"activePageId": active, "pages": pages})
            return
        assert method == "GET", f"Unexpected write to {path}"
        if path == "/api/playback" and playback_failed:
            route.fulfill(status=503)
        elif path == "/api/focus-timer" and hold_focus:
            pending_focus.append(route)
        elif path == "/api/tasks" and tasks_offline:
            route.abort("internetdisconnected")
        elif path == "/api/calendar":
            route.fulfill(status=500)
        else:
            fixtures = {
                "/api/settings/preferences": {"timeZone": "Australia/Melbourne", "appearance": {
                    "mode": "fixed", "fixedPalette": palette,
                    "dayPalette": "paper", "dayStart": "07:00", "nightPalette": "carbon", "nightStart": "21:00",
                }},
                "/api/health": {"status": "healthy"},
                "/api/playback": playback,
                "/api/weather": weather,
                "/api/focus-timer": timer,
                "/api/tasks": [],
                "/api/tasks/priorities": {
                    "date": "2026-12-28", "refreshAfterMs": 90_000, "priorities": [], "availableTasks": [],
                },
            }
            if path in fixtures:
                route.fulfill(json=fixtures[path])
            else:
                route.fulfill(status=404)

    page.emulate_media(reduced_motion="reduce")
    page.clock.install(time="2026-12-28T00:00:00Z")
    page.route("**/api/**", serve)
    # Keep background backend navigation separate from the REST fixture.
    page.route_web_socket("**/api/dashboard/updates", lambda socket: None)
    page.goto(url)
    dashboard = page.locator(".dashboard")
    main = dashboard.get_by_role("main")
    rail = dashboard.get_by_role("navigation", name="Dashboard", exact=True)
    modules = main.get_by_role("navigation", name="Modules")
    track = modules.get_by_text(track_title, exact=True)
    focus_loading = modules.get_by_text("Loading focus timer…", exact=True)
    stale = modules.get_by_text("Stale · Last updated", exact=False)
    calendar_error = modules.get_by_text("Could not load the calendar.", exact=True)

    expect(focus_loading).to_be_visible()
    expect(track).to_be_visible()
    expect(modules.get_by_text("Playing · Sample playback", exact=True)).to_be_visible()
    expect(modules.get_by_text("No tasks yet.", exact=True)).to_be_visible()
    expect(calendar_error).to_be_visible()
    expect(stale.locator("time")).to_have_attribute("datetime", updated)
    expect(modules.get_by_role("button", name="Productivity", exact=True)).to_be_enabled()

    hold_focus = False
    pending_focus[-1].fulfill(json=timer)
    expect(modules.get_by_text("Focus 1:10 · Focusing", exact=True)).to_be_visible()
    timer.update(status="Completed", remainingMs=0)
    page.clock.fast_forward(1000)
    expect(modules.get_by_text("Focus 0:00 · Focus session complete", exact=True)).to_be_visible()

    for palette in PALETTES:
        with page.expect_response("**/api/settings/preferences"):
            page.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
        expect(dashboard).to_have_css("background-color", PALETTES[palette])
        expect_contrast(main.locator(".home__time"), "color", 3)
        expect_contrast(main.locator(".home__date"), "color", 4.5)
        for text in (track, calendar_error, stale):
            expect_contrast(text, "color", 4.5)
        expect_controls_accessible(dashboard)
        expect_rail_layout(rail)
        assert modules.evaluate("""nav => Array.from(nav.querySelectorAll('.home__module')).every(card => {
            const bounds = card.getBoundingClientRect();
            const text = document.createRange();
            text.selectNodeContents(card);
            return Array.from(text.getClientRects()).every(line =>
                line.left >= bounds.left && line.right <= bounds.right &&
                line.top >= bounds.top && line.bottom <= bounds.bottom);
        })""")
        assert main.evaluate("element => element.getAnimations({subtree: true}).length === 0")

    playback_failed = True
    page.clock.fast_forward(60_000)
    expect(modules.get_by_text("Playback unavailable.", exact=True)).to_be_visible()
    expect(track).to_have_count(0)
    expect(calendar_error).to_be_visible()
    expect(stale.locator("time")).to_have_attribute("datetime", updated)

    # Tab from the rail to the first shortcut and activate it with the keyboard.
    rail.get_by_role("button", name="Productivity", exact=True).focus()
    page.keyboard.press("Tab")
    shortcut = modules.get_by_role("button", name="Spotify", exact=True)
    expect(shortcut).to_be_focused()
    expect(shortcut).to_have_css("outline-style", "solid")
    box = shortcut.bounding_box()
    pointer_drag(shortcut, box["x"] + 100, box["y"] + 24, -80, pointer_type="touch")
    assert selections == []
    shortcut.focus()
    page.keyboard.press("Enter")
    expect(rail.get_by_role("button", name="Spotify", exact=True)).to_have_attribute("aria-current", "page")

    tasks_offline = True
    rail.get_by_role("button", name="Home", exact=True).tap()
    expect(modules.get_by_text("Tasks unavailable.", exact=True)).to_be_visible()
    expect(modules.get_by_text("Focus 0:00 · Focus session complete", exact=True)).to_be_visible()
    expect(calendar_error).to_be_visible()
    expect(stale).to_be_visible()
    modules.get_by_role("button", name="Productivity", exact=True).tap()
    expect(rail.get_by_role("button", name="Productivity", exact=True)).to_have_attribute("aria-current", "page")
    assert selections == ["spotify", "home", "productivity"]
