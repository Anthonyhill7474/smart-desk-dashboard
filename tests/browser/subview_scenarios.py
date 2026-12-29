"""Exercise the shared tab and swipe behavior on the Spotify fixture."""

from urllib.parse import urlsplit

from playwright.sync_api import expect

from design_tokens_scenarios import expect_contrast


def touch_drag(cdp, x, y, dx, dy=0, *, cancel=False):
    def send(event, points):
        cdp.send("Input.dispatchTouchEvent", {"type": event, "touchPoints": points})

    send("touchStart", [{"x": x, "y": y}])
    for step in range(1, 5):
        send("touchMove", [{"x": x + dx * step / 4, "y": y + dy * step / 4}])
    send("touchCancel" if cancel else "touchEnd", [])


def pointer_drag(target, x, y, dx, dy=0, *, pointer_type="pen", cancel=None):
    event = {"pointerType": pointer_type, "pointerId": 42, "isPrimary": True, "button": 0}
    target.dispatch_event("pointerdown", {**event, "clientX": x, "clientY": y})
    end = {**event, "clientX": x + dx, "clientY": y + dy}
    if cancel:
        target.dispatch_event(cancel, end)
    target.dispatch_event("pointerup", end)


def verify_subviews(page, url):
    page.emulate_media(reduced_motion="no-preference")
    cdp = page.context.new_cdp_session(page)
    active = "spotify"
    playback_stage = "loading"
    device_stage = "loading"
    navigation_writes = []
    device_reads = []
    playback_writes = []
    track = {
        "title": "Fixture track", "artist": "Fixture artist", "album": "Fixture album",
        "artworkUrl": None, "durationMs": 120_000,
    }
    playback = {
        "track": track, "progressMs": 0, "isPlaying": False, "volume": 50, "device": "Fixture speaker",
        "isSpotify": True, "canChangeVolume": True,
    }

    def problem(route, code, status):
        route.fulfill(status=status, content_type="application/problem+json",
                      json={"type": f"urn:smartdesk:playback:{code}", "status": status})

    def fixture(route):
        nonlocal active
        path = urlsplit(route.request.url).path
        if path == "/api/navigation":
            if route.request.method == "PUT":
                active = route.request.post_data_json["pageId"]
                navigation_writes.append(active)
            route.fulfill(json={"activePageId": active,
                                "pages": [{"id": "home", "label": "Home"}, {"id": "spotify", "label": "Spotify"}]})
        elif path == "/api/playback":
            if playback_stage == "disconnected":
                problem(route, "disconnected", 503)
            elif playback_stage == "ready":
                route.fulfill(json=playback)
        elif path == "/api/playback/devices":
            device_reads.append(device_stage)
            if device_stage == "empty":
                route.fulfill(json=[])
            elif device_stage == "error":
                problem(route, "rate-limited", 429)
            elif device_stage == "ready":
                route.fulfill(json=[{"id": "speaker", "name": "Fixture speaker", "isActive": False,
                                     "isSelectable": True}])
        elif path == "/api/playback/next":
            playback_writes.append(path)
            route.fulfill(json=playback)
        else:
            route.fulfill(status=404)

    page.route("**/api/**", fixture)
    page.route_web_socket("**/api/dashboard/updates", lambda socket: None)
    page.goto(url, wait_until="domcontentloaded")
    main = page.get_by_role("main")
    nav = page.get_by_role("navigation", name="Dashboard", exact=True)
    tablist = main.get_by_role("tablist", name="Spotify views")
    playing = tablist.get_by_role("tab", name="Playing", exact=True)
    lyrics = tablist.get_by_role("tab", name="Lyrics", exact=True)
    devices = tablist.get_by_role("tab", name="Devices", exact=True)
    playing_panel = main.get_by_role("tabpanel", name="Playing", exact=True)
    lyrics_panel = main.get_by_role("tabpanel", name="Lyrics", exact=True)
    devices_panel = main.get_by_role("tabpanel", name="Devices", exact=True)

    def expect_selected(tab, panel):
        expect(tab).to_have_attribute("aria-selected", "true")
        expect(tab).to_have_attribute("tabindex", "0")
        expect(tablist.locator('[aria-selected="false"][tabindex="-1"]')).to_have_count(2)
        expect(panel).to_have_attribute("id", tab.get_attribute("aria-controls"))
        expect(panel).to_have_attribute("aria-labelledby", tab.get_attribute("id"))
        expect(panel).to_be_visible()
        expect(main.get_by_role("tabpanel")).to_have_count(1)

    expect_selected(playing, playing_panel)
    expect(playing_panel.get_by_text("Loading playback…")).to_be_visible()
    lyrics.tap()
    expect(lyrics_panel.get_by_text("Loading playback…")).to_be_visible()
    devices.tap()
    expect_selected(devices, devices_panel)
    expect(devices_panel.get_by_text("Loading playback…")).to_be_visible()
    assert not device_reads

    playback_stage = "disconnected"
    page.reload(wait_until="domcontentloaded")
    expect_selected(playing, playing_panel)

    expect(playing_panel.get_by_text("Spotify is disconnected.")).to_be_visible()
    lyrics.tap()
    expect(lyrics_panel.get_by_text("Spotify is disconnected.")).to_be_visible()
    devices.tap()
    expect(devices_panel.get_by_text("Spotify is disconnected.")).to_be_visible()
    assert not device_reads
    playback_stage = "ready"
    with page.expect_request("**/api/playback/devices"):
        devices_panel.get_by_role("button", name="Retry").tap()
    expect(devices_panel.get_by_text("Loading devices…")).to_be_visible()

    # Leaving an in-flight list permits a fresh read on reopening.
    playing.tap()
    expect(playing_panel.get_by_role("heading", name=track["title"])).to_be_visible()
    device_stage = "empty"
    devices.tap()
    expect(devices_panel.get_by_text("No playback devices are available. Device selection is unavailable.")).to_be_visible()
    assert "loading" in device_reads and "empty" in device_reads
    device_stage = "error"
    devices_panel.get_by_role("button", name="Refresh devices").tap()
    expect(devices_panel.get_by_text("Spotify playback is rate limited. Try again later.")).to_be_visible()
    device_stage = "ready"
    devices_panel.get_by_role("button", name="Retry").tap()
    device = devices_panel.get_by_label("Playback device", exact=True)
    expect(device).to_be_enabled()

    lyrics.tap()
    expect(lyrics_panel.get_by_text("Lyrics are unavailable for this track.")).to_be_visible()
    lyrics.focus()
    page.keyboard.press("ArrowLeft")
    expect_selected(playing, playing_panel)
    expect(playing).to_be_focused()
    expect(playing).to_have_css("outline-style", "solid")
    page.keyboard.press("ArrowLeft")
    expect_selected(playing, playing_panel)
    page.keyboard.press("End")
    expect_selected(devices, devices_panel)
    page.keyboard.press("Home")
    expect_selected(playing, playing_panel)
    page.keyboard.press("ArrowRight")
    expect_selected(lyrics, lyrics_panel)
    page.keyboard.press("ArrowRight")
    expect_selected(devices, devices_panel)
    page.keyboard.press("Tab")
    expect(devices_panel).to_be_focused()
    playing.tap()
    expect(playing_panel).to_have_css("animation-duration", "0.2s")
    assert tablist.evaluate("""tabs => {
        const header = tabs.parentElement;
        const heading = header.querySelector('h1').getBoundingClientRect();
        const bounds = tabs.getBoundingClientRect();
        return bounds.left > heading.right && bounds.top < heading.bottom &&
            bounds.right <= innerWidth && Array.from(tabs.children).every(tab =>
                tab.offsetWidth >= 48 && tab.offsetHeight >= 48);
    }""")

    art = playing_panel.get_by_text("Artwork unavailable", exact=True)
    art.scroll_into_view_if_needed()
    box = art.bounding_box()
    x, y = box["x"] + box["width"] / 2, box["y"] + box["height"] / 2
    touch_drag(cdp, x, y, 100)  # First view does not wrap.
    touch_drag(cdp, x, y, -100, cancel=True)
    pointer_drag(art, x, y, -59)
    pointer_drag(art, x, y, -60, 40)
    pointer_drag(art, x, y, -100, pointer_type="mouse")
    pointer_drag(art, x, y, -100, cancel="lostpointercapture")
    expect_selected(playing, playing_panel)
    touch_drag(cdp, x, y, -100)
    expect_selected(lyrics, lyrics_panel)
    touch_drag(cdp, x, y, -100)
    expect_selected(devices, devices_panel)
    box = devices_panel.bounding_box()
    dx, dy = box["x"] + box["width"] / 2, box["y"] + 130
    touch_drag(cdp, dx, dy, -100)  # Last view does not wrap.
    expect_selected(devices, devices_panel)
    touch_drag(cdp, dx, dy, 100)
    expect_selected(lyrics, lyrics_panel)
    touch_drag(cdp, dx, dy, 100)
    expect_selected(playing, playing_panel)

    page.emulate_media(reduced_motion="reduce")
    pointer_drag(art, x, y, -60)
    expect_selected(lyrics, lyrics_panel)
    expect(lyrics_panel).to_have_css("animation-name", "none")
    devices.tap()
    expect_selected(devices, devices_panel)
    expect(devices_panel).to_have_css("animation-name", "none")
    box = device.bounding_box()
    pointer_drag(device, box["x"] + 5, box["y"] + 5, 100)
    device.select_option("speaker")
    expect(device).to_have_value("speaker")
    expect(devices_panel.get_by_role("button", name="Switch device")).to_be_enabled()
    expect_selected(devices, devices_panel)

    playing.tap()
    next_track = playing_panel.get_by_role("button", name="Next", exact=True)
    box = next_track.bounding_box()
    touch_drag(cdp, box["x"] + box["width"] / 2, box["y"] + box["height"] / 2, -110)
    expect_selected(playing, playing_panel)
    assert not playback_writes
    with page.expect_response("**/api/playback/next"):
        next_track.tap()
    assert len(playback_writes) == 1

    # Use native controls in the swipe region without adding controls to Spotify.
    playing_panel.evaluate("""panel => panel.insertAdjacentHTML('beforeend', `
        <div id="subview-input-fixture">
          <input aria-label="Fixture level" type="range" value="75" style="width: 240px">
          <input aria-label="Fixture draft" type="text">
          <style>#subview-scroll-fixture::-webkit-scrollbar { width: 20px }</style>
          <div id="subview-scroll-fixture" style="height: 80px; overflow-y: scroll">
            <div style="height: 250px">Scrollable list</div>
          </div>
          <div style="height: 600px">Scroll fixture</div>
        </div>
    `)""")
    slider = playing_panel.get_by_role("slider", name="Fixture level")
    slider.scroll_into_view_if_needed()
    box = slider.bounding_box()
    touch_drag(cdp, box["x"] + box["width"] * 0.75, box["y"] + box["height"] / 2, -100)
    assert int(slider.input_value()) < 60
    expect_selected(playing, playing_panel)

    draft = playing_panel.get_by_role("textbox", name="Fixture draft")
    draft.fill("Retain input")
    box = draft.bounding_box()
    pointer_drag(draft, box["x"] + 110, box["y"] + 10, -100)
    draft.press("End")
    draft.press("x")
    expect(draft).to_have_value("Retain inputx")
    expect_selected(playing, playing_panel)

    scrollable = playing_panel.locator("#subview-scroll-fixture")
    scrollable.scroll_into_view_if_needed()
    corner = scrollable.evaluate("""element => {
        const box = element.getBoundingClientRect();
        return {x: box.right - 5, y: box.top + 20, hasGutter: box.width - element.clientWidth >= 20};
    }""")
    assert corner["hasGutter"]
    pointer_drag(scrollable, corner["x"], corner["y"], -100)
    expect_selected(playing, playing_panel)

    main.evaluate("element => { element.scrollTop = 0; }")
    touch_drag(cdp, x, y, -10, -140)
    page.wait_for_function("document.querySelector('main').scrollTop > 30")
    expect_selected(playing, playing_panel)
    playing_panel.locator("#subview-input-fixture").evaluate("fixture => fixture.remove()")

    assert not navigation_writes
    devices.tap()
    nav.get_by_role("button", name="Home", exact=True).tap()
    expect(nav.get_by_role("button", name="Home", exact=True)).to_have_attribute("aria-current", "page")
    nav.get_by_role("button", name="Spotify", exact=True).tap()
    expect_selected(devices, devices_panel)
    assert navigation_writes == ["home", "spotify"]
    page.reload(wait_until="domcontentloaded")
    expect_selected(playing, playing_panel)

    # A fixture can report a ready backend while the dashboard itself is on a different origin.
    page.route("**/api/settings/integrations", lambda route: route.fulfill(json={
        "spotify": "disconnected", "spotifyAuthorization": "configured",
        "spotifyPlaybackSelected": True, "spotifyLoopbackAvailable": True,
    }))
    expect(main.get_by_text("forward that loopback port", exact=False)).to_be_visible()
    expect(main.get_by_role("link", name="Connect Spotify")).to_have_count(0)


def verify_lyrics(page, url):
    page.emulate_media(reduced_motion="reduce")
    page.clock.install()
    cdp = page.context.new_cdp_session(page)
    playback = {
        "track": {
            "title": "Window Signal", "artist": "Copper Meridian", "album": "Quiet Orbit",
            "artworkUrl": None, "durationMs": 184_000, "lyricsFixtureId": "window-signal",
        },
        "progressMs": 7_000, "isPlaying": False, "volume": 50, "device": "Demo Desk Speaker",
    }
    stall_refresh = False

    def fixture(route):
        path = urlsplit(route.request.url).path
        if path == "/api/navigation":
            route.fulfill(json={"activePageId": "spotify", "pages": [{"id": "spotify", "label": "Spotify"}]})
        elif path == "/api/playback":
            if not stall_refresh:
                route.fulfill(json=playback)
        elif path == "/api/playback/play":
            route.fulfill(json={**playback, "progressMs": 70_000, "isPlaying": True})
        elif path == "/api/playback/pause":
            route.fulfill(json={**playback, "progressMs": 72_000})
        else:
            route.fulfill(status=404)

    page.route("**/api/**", fixture)
    page.route_web_socket("**/api/dashboard/updates", lambda socket: None)
    page.goto(url, wait_until="domcontentloaded")
    main = page.get_by_role("main")
    lyrics = main.get_by_role("tab", name="Lyrics", exact=True)
    lyrics.tap()
    panel = main.get_by_role("tabpanel", name="Lyrics", exact=True)
    reading = panel.get_by_role("list", name="Timed lyrics")
    current = reading.locator('[aria-current="true"]')
    expect(current).to_contain_text("narrow strip of afternoon beneath the door")
    expect(panel.get_by_text("Synthetic lyrics", exact=True)).to_be_visible()
    expect(panel).to_have_css("animation-name", "none")
    expect_contrast(current, "color", 4.5)
    expect_contrast(reading.get_by_text("One window borrows daylight"), "color", 4.5)
    assert current.evaluate("""line => {
        const list = line.parentElement;
        const bounds = line.getBoundingClientRect();
        const rail = document.querySelector('.dashboard__nav').getBoundingClientRect();
        const follow = document.querySelector('.spotify-lyrics__follow').getBoundingClientRect();
        return line.clientHeight > parseFloat(getComputedStyle(line).lineHeight)
            && line.scrollWidth <= line.clientWidth && list.scrollWidth <= list.clientWidth
            && bounds.bottom <= list.getBoundingClientRect().bottom && follow.bottom < rail.top;
    }""")

    box = reading.bounding_box()
    x, y = box["x"] + box["width"] / 2, box["y"] + box["height"] / 2
    touch_drag(cdp, x, y, 5, -120)
    expect(lyrics).to_have_attribute("aria-selected", "true")
    return_to_line = panel.get_by_role("button", name="Return to current line")
    expect(return_to_line).to_be_visible()
    size = return_to_line.bounding_box()
    assert size["width"] >= 48 and size["height"] >= 48
    panel.get_by_role("button", name="Play", exact=True).tap()
    expect(current).to_have_text("I fold the corners inward")
    expect(return_to_line).to_be_visible()
    panel.get_by_role("button", name="Pause", exact=True).tap()
    reading.focus()
    page.keyboard.press("Tab")
    expect(return_to_line).to_be_focused()
    expect(return_to_line).to_have_css("outline-style", "solid")
    page.keyboard.press("Enter")
    expect(panel.get_by_role("button", name="Following playback")).to_be_focused()
    expect(current).to_be_in_viewport(ratio=1)
    reading.focus()
    page.keyboard.press("Home")
    expect(return_to_line).to_be_visible()
    return_to_line.tap()
    expect(current).to_be_in_viewport(ratio=1)

    touch_drag(cdp, x, y, -110)
    expect(main.get_by_role("tab", name="Devices")).to_have_attribute("aria-selected", "true")
    devices_box = main.get_by_role("tabpanel", name="Devices").bounding_box()
    touch_drag(cdp, x, devices_box["y"] + devices_box["height"] / 2, 110)
    expect(lyrics).to_have_attribute("aria-selected", "true")

    stall_refresh = True
    page.clock.run_for(16_000)
    expect(panel.get_by_text("Lyrics timing is stale.", exact=False)).to_be_visible()
    expect(current).to_have_count(0)
    stall_refresh = False
    panel.get_by_role("button", name="Refresh playback").tap()
    expect(current).to_contain_text("narrow strip of afternoon")
