"""Exercise F088 with local OAuth pages and synthetic status and playback."""

from playwright.sync_api import expect

from design_tokens_scenarios import expect_controls_accessible, expect_rail_layout


def verify_spotify_connection(page, url):
    authorization_path = "/api/integrations/spotify"
    status_path = "/api/settings/integrations"
    status_response = page.request.get(url + status_path)
    assert status_response.ok
    snapshot = status_response.json()
    assert snapshot == {
        "spotify": "disconnected", "spotifyAuthorization": "configured",
        "spotifyPlaybackSelected": True, "spotifyLoopbackAvailable": True,
    }
    title = "SyntheticTrackWithAnUnbrokenTitle" * 3
    artist = "SyntheticArtistWithAnUnbrokenName" * 3
    album = "SyntheticAlbumWithAnUnbrokenName" * 3

    def playback(route):
        if snapshot["spotify"] != "available":
            route.continue_()
            return
        route.fulfill(json={
            "track": {"title": title, "artist": artist, "album": album,
                      "artworkUrl": "/fixture-missing-art.png", "durationMs": 100_000},
            "progressMs": 3250, "isPlaying": False, "volume": None, "device": None,
            "isSpotify": True, "isReadOnly": True,
        })

    page.route("**" + status_path, lambda route: route.fulfill(json={
        **snapshot, "authorizationUrl": "https://fixture.invalid/", "token": "unused-fixture-value",
    }))
    page.route("**/api/playback", playback)
    page.route("**/api/playback/devices", lambda route: route.fulfill(json=[
        {"id": "fixture-speaker", "name": "Synthetic speaker", "isActive": False, "isSelectable": True},
        {"id": None, "name": "Restricted speaker", "isActive": False, "isSelectable": False},
    ]))
    page.route("**/api/playback/device", lambda route: route.fulfill(
        status=409, content_type="application/problem+json",
        json={"type": "urn:smartdesk:playback:device-unavailable"},
    ))

    page.goto(url)
    main = page.get_by_role("main")
    nav = page.get_by_role("navigation", name="Dashboard", exact=True)
    dashboard = page.locator(".dashboard")

    def open_module(name):
        button = nav.get_by_role("button", name=name, exact=True)
        button.tap()
        expect(button).to_have_attribute("aria-current", "page")

    open_module("Spotify")
    expect(main.get_by_text("Authorization is required to use Spotify playback.", exact=True)).to_be_visible()
    connect = main.get_by_role("link", name="Connect Spotify", exact=True)
    expect(connect).to_have_attribute("href", url + authorization_path)
    expect_controls_accessible(dashboard)
    connect.tap()
    page.wait_for_url(url + authorization_path)
    expect(page.get_by_text("over SSH", exact=False)).to_be_visible()
    expect(page.locator('form[action$="/connect"]')).to_have_attribute("method", "post")
    page.get_by_role("link", name="Back to dashboard").click()
    page.wait_for_url(url + "/")
    expect(connect).to_be_visible()

    for name in ("Home", "Calendar", "Weather", "Productivity", "Fitness", "Investments", "Device Settings"):
        open_module(name)
        expect(main.get_by_role("heading", level=1)).to_be_visible()
    expect(connect).to_be_visible()
    expect_rail_layout(nav)

    snapshot["spotifyAuthorization"] = "not-configured"
    expect(main.get_by_text("Spotify authorization is not configured.", exact=False)).to_be_visible()
    expect(connect).to_have_count(0)
    open_module("Spotify")
    expect(main.get_by_text("Spotify authorization is not configured.", exact=False)).to_be_visible()
    snapshot.update(spotifyAuthorization="configured", spotify="error")
    expect(main.get_by_text("Spotify credential storage is unavailable.", exact=False)).to_be_visible()
    expect(connect).to_have_count(0)
    open_module("Device Settings")
    expect(main.get_by_text("Spotify credential storage is unavailable.", exact=False)).to_be_visible()
    snapshot.update(spotify="disconnected", spotifyLoopbackAvailable=False)
    expect(main.get_by_text("forward that loopback port", exact=False)).to_be_visible()
    expect(connect).to_have_count(0)
    snapshot.update(spotify="available", spotifyLoopbackAvailable=True)
    disconnect = main.get_by_role("link", name="Disconnect Spotify", exact=True)
    expect(disconnect).to_be_visible()
    disconnect.press("Tab")
    page.keyboard.press("Shift+Tab")
    expect(disconnect).to_be_focused()
    expect(disconnect).to_have_css("outline-style", "solid")
    page.keyboard.press("Enter")
    page.wait_for_url(url + authorization_path)
    expect(page.locator('form[action$="/disconnect"]')).to_have_attribute("method", "post")
    page.get_by_role("link", name="Back to dashboard").click()
    expect(disconnect).to_be_visible()

    open_module("Spotify")
    expect(main.get_by_role("heading", name=title, exact=True)).to_be_visible()
    for value in (artist, album, "Artwork unavailable", "Paused · No playback device"):
        expect(main.get_by_text(value, exact=True)).to_be_visible()
    expect_controls_accessible(dashboard)
    expect_rail_layout(nav)
    main.get_by_role("tab", name="Devices").tap()
    expect(main.get_by_role("heading", name="Playback devices")).to_be_visible()
    expect(main.get_by_text("No playback device", exact=True)).to_be_visible()
    chooser = main.get_by_label("Playback device", exact=True)
    expect(chooser.get_by_role("option", name="Restricted speaker (unsupported)")).to_be_disabled()
    chooser.select_option("fixture-speaker")
    main.get_by_role("button", name="Switch device").tap()
    expect(main.get_by_text("The playback device is unavailable.", exact=False)).to_be_visible()
    expect(main.get_by_role("tab", name="Devices")).to_have_attribute("aria-selected", "true")
    expect_controls_accessible(dashboard)

    snapshot["spotify"] = "stale"
    expect(connect).to_be_visible()
    expect(main.get_by_role("tablist", name="Spotify views")).to_have_count(0)
    snapshot["spotify"] = "available"
    expect(main.get_by_role("tab", name="Devices")).to_have_attribute("aria-selected", "true")
    with page.context.browser.new_context() as other:
        owner = other.new_page()
        owner.goto(url + authorization_path)
        with owner.expect_response(lambda response: response.url.endswith("/disconnect")) as result:
            owner.get_by_role("button", name="Disconnect Spotify").click()
        assert result.value.status == 303
        # Model the status the backend publishes after the owner's POST.
        snapshot["spotify"] = "disconnected"
    expect(connect).to_be_visible()
    open_module("Device Settings")
    expect(connect).to_be_visible()
    expect(disconnect).to_have_count(0)
