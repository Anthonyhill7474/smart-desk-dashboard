"""Touch, simulated input, and storage workflows at the dashboard resolution."""

from playwright.sync_api import expect

from design_tokens_scenarios import verify_design_tokens
from subview_scenarios import verify_lyrics, verify_subviews


VIEWPORT = {"width": 1024, "height": 600}
OPEN_TASK = "Review the dashboard"
COMPLETED_TASK = "Check the simulator"
LIVE_INTERRUPTION = "Dashboard updates interrupted. Reconnecting…"


def dashboard_navigation(page):
    return page.get_by_role("navigation", name="Dashboard", exact=True)


def expect_active(page, name):
    expect(dashboard_navigation(page).get_by_role("button", name=name, exact=True)).to_have_attribute(
        "aria-current", "page",
    )
    main = page.get_by_role("main")
    if name in ("Calendar", "Weather", "Fitness", "Investments"):
        expect(main.get_by_role("tablist", name=f"{name} views")).to_be_visible()
    elif name == "Productivity":
        tabs = main.get_by_role("tablist", name="Productivity views")
        selected = tabs.get_by_role("tab", selected=True)
        expect(selected).to_be_visible()
        title = {"Focus": "Focus", "Tasks": "Tasks", "Priorities": "Daily priorities"}[selected.inner_text()]
        expect(main.get_by_role("heading", name=title, exact=True, level=1)).to_be_visible()
    elif name == "Spotify":
        expect(main.get_by_role("heading", name="Spotify", exact=True).or_(
            main.get_by_role("heading", name="Playback devices", exact=True)).or_(
            main.get_by_role("heading", name="Lyrics", exact=True))).to_be_visible()
    else:
        heading = "Smart Desk Dashboard" if name == "Home" else name
        expect(main.get_by_role("heading", name=heading, exact=True)).to_be_visible()


def touch_page(page, name):
    dashboard_navigation(page).get_by_role("button", name=name, exact=True).tap()
    expect_active(page, name)


def expect_controls_fit(page, *groups):
    # Simulator interaction can scroll the document below the device preview.
    page.evaluate("window.scrollTo(0, 0)")
    for group in groups:
        expect(group).to_be_visible()
        controls = group.locator("button, input")
        assert controls.count() > 0
        for control in controls.all():
            expect(control).to_be_visible()
            box = control.bounding_box()
            label = control.get_attribute("aria-label") or control.text_content() or control.get_attribute("id")
            assert box is not None, f"{label} has no layout box"
            assert box["width"] >= 48 and box["height"] >= 48, f"{label} is too small: {box}"
            assert (
                0 <= box["x"] <= VIEWPORT["width"] - box["width"]
                and 0 <= box["y"] <= VIEWPORT["height"] - box["height"]
            ), f"{label} falls outside the 1024 × 600 viewport: {box}"
            expect(control).to_be_in_viewport(ratio=0.99)


def verify_controls(page, url):
    page.goto(url, timeout=15_000)
    main = page.get_by_role("main")
    nav = dashboard_navigation(page)
    simulator = page.get_by_role("region", name="Hardware simulator")
    modules = main.get_by_role("navigation", name="Modules", exact=True)

    def press(name):
        simulator.get_by_role("button", name=name, exact=True).click()

    def expect_backend_page(page_id, label):
        expect_active(page, label)
        response = page.request.get(f"{url}/api/navigation")
        assert response.ok
        assert response.json()["activePageId"] == page_id
        expect(nav.locator('[aria-current="page"]')).to_have_count(1)

    expect_active(page, "Home")
    expect(main.get_by_text("Backend: healthy", exact=True)).to_be_visible()
    expect(main.get_by_text("Hardware: available", exact=True)).to_be_visible()
    assert page.locator(".dashboard--preview").evaluate(
        "(element) => [element.clientWidth, element.clientHeight]"
    ) == [VIEWPORT["width"], VIEWPORT["height"]]
    expect_controls_fit(page, nav, modules)

    modules.get_by_role("button", name="Spotify", exact=True).tap()
    expect_active(page, "Spotify")
    expect(main.get_by_role("heading", name="Window Signal", exact=True)).to_be_visible()
    expect_controls_fit(page, main.get_by_role("group", name="Playback controls"),
                        main.get_by_role("group", name="Volume controls"))

    press("Button 5")
    expect(main.get_by_role("heading", name="Paper Antenna", exact=True)).to_be_visible()
    press("Button 4")
    expect(main.get_by_role("heading", name="Window Signal", exact=True)).to_be_visible()
    expect(main.get_by_text("Volume 50%", exact=True)).to_be_visible()
    press("Rotate clockwise")
    expect(main.get_by_text("Volume 55%", exact=True)).to_be_visible()
    press("Rotate counter-clockwise")
    expect(main.get_by_text("Volume 50%", exact=True)).to_be_visible()
    press("Press encoder")
    expect(main.get_by_text("Playing · Demo Desk Speaker", exact=True)).to_be_visible()
    press("Press encoder")
    expect(main.get_by_text("Paused · Demo Desk Speaker", exact=True)).to_be_visible()

    devices = main.get_by_role("tab", name="Devices", exact=True)
    devices.tap()
    expect(main.get_by_text("Device selection is unavailable.", exact=True)).to_be_visible()

    def expect_playback_input(control, expected, tab=devices):
        with page.expect_response(f"{url}/api/playback") as refresh:
            press(control)
        assert refresh.value.ok
        playback = refresh.value.json()
        for field, value in expected.items():
            assert (playback["track"]["title"] if field == "title" else playback[field]) == value
        expect(tab).to_have_attribute("aria-selected", "true")
        expect_backend_page("spotify", "Spotify")

    expect_playback_input("Button 5", {"title": "Paper Antenna"})
    expect_playback_input("Button 4", {"title": "Window Signal"})
    expect_playback_input("Rotate clockwise", {"volume": 55})
    expect_playback_input("Rotate counter-clockwise", {"volume": 50})
    expect_playback_input("Press encoder", {"isPlaying": True})
    expect_playback_input("Press encoder", {"isPlaying": False})

    lyrics = main.get_by_role("tab", name="Lyrics", exact=True)
    lyrics.tap()
    expect(main.get_by_role("list", name="Timed lyrics")).to_be_visible()
    expect_playback_input("Button 5", {"title": "Paper Antenna"}, lyrics)
    expect(main.get_by_text("Lyrics are unavailable for this track.")).to_be_visible()
    expect_playback_input("Button 4", {"title": "Window Signal"}, lyrics)
    expect(main.get_by_role("list", name="Timed lyrics")).to_be_visible()
    expect_playback_input("Rotate clockwise", {"volume": 55}, lyrics)
    expect_playback_input("Rotate counter-clockwise", {"volume": 50}, lyrics)
    expect_playback_input("Press encoder", {"isPlaying": True}, lyrics)
    expect(main.get_by_role("button", name="Pause", exact=True)).to_be_visible()
    expect_playback_input("Press encoder", {"isPlaying": False}, lyrics)
    devices.tap()

    press("Button 2")
    expect_backend_page("calendar", "Calendar")
    press("Button 2")
    expect_backend_page("weather", "Weather")
    press("Button 2")
    expect_backend_page("productivity", "Productivity")
    press("Button 3")
    expect_backend_page("weather", "Weather")
    press("Button 3")
    expect_backend_page("calendar", "Calendar")
    press("Button 3")
    expect_backend_page("spotify", "Spotify")
    expect(devices).to_have_attribute("aria-selected", "true")
    press("Button 1")
    expect_backend_page("home", "Home")
    touch_page(page, "Spotify")
    expect(devices).to_have_attribute("aria-selected", "true")
    main.get_by_role("tab", name="Playing", exact=True).tap()
    expect(main.get_by_role("heading", name="Window Signal", exact=True)).to_be_visible()

    press("Button 2")
    expect_active(page, "Calendar")
    press("Button 2")
    expect_active(page, "Weather")
    press("Button 2")
    expect_active(page, "Productivity")
    timer = main.get_by_role("region", name="Focus timer")
    duration = timer.get_by_label("Duration (seconds)")
    expect(duration).to_have_value("1500")
    expect_controls_fit(page, timer.get_by_role("group", name="Session controls"),
                        timer.get_by_role("group", name="Duration controls"))
    press("Rotate clockwise")
    expect(duration).to_have_value("1560")
    press("Rotate counter-clockwise")
    expect(duration).to_have_value("1500")
    press("Press encoder")
    expect(timer.get_by_role("status")).to_have_text("Focusing")
    started = page.request.get(f"{url}/api/focus-timer").json()
    led3 = simulator.locator(".simulator__led-state").nth(2)
    expect(led3).to_contain_text("rgb(0, 96, 255)")

    tasks_tab = main.get_by_role("tab", name="Tasks", exact=True)
    priorities_tab = main.get_by_role("tab", name="Priorities", exact=True)
    tasks_tab.tap()
    press("Rotate clockwise")
    press("Press encoder")
    expect(led3).to_contain_text("rgb(255, 160, 0)")
    priorities_tab.tap()
    press("Button 1")
    expect_active(page, "Home")
    expect(led3).to_contain_text("rgb(255, 160, 0)")
    touch_page(page, "Productivity")
    expect(priorities_tab).to_have_attribute("aria-selected", "true")
    main.get_by_role("tab", name="Focus", exact=True).tap()
    expect(timer.get_by_role("status")).to_have_text("Paused")
    paused = page.request.get(f"{url}/api/focus-timer").json()
    assert paused["sessionId"] == started["sessionId"]
    assert paused["durationSeconds"] == started["durationSeconds"] == 1500
    assert 0 < paused["remainingMs"] <= started["remainingMs"]
    priorities_tab.tap()
    press("Press encoder")
    expect(led3).to_contain_text("rgb(0, 96, 255)")
    main.get_by_role("tab", name="Focus", exact=True).tap()
    expect(timer.get_by_role("status")).to_have_text("Focusing")
    assert page.request.get(f"{url}/api/focus-timer").json()["sessionId"] == started["sessionId"]
    timer.get_by_role("button", name="Reset", exact=True).tap()
    expect(timer.get_by_role("status")).to_have_text("Ready")
    expect(led3).to_contain_text("Off")

    press("Button 3")
    expect_active(page, "Weather")
    press("Button 3")
    expect_active(page, "Calendar")
    press("Button 3")
    expect_active(page, "Spotify")
    press("Button 1")
    expect_active(page, "Home")

    press("Button 3")
    expect_backend_page("device-settings", "Device Settings")
    press("Button 2")
    expect_backend_page("home", "Home")
    touch_page(page, "Device Settings")
    expect_backend_page("device-settings", "Device Settings")
    expect(main.get_by_text("Simulated", exact=True)).to_be_visible()
    hardware = main.get_by_role("status", name="Hardware connection")
    expect(hardware).to_have_text("Connected")
    integrations = main.get_by_role("region", name="Integrations")
    expect(integrations.get_by_role("status")).to_have_text("Disconnected")
    expect_controls_fit(page, integrations)
    integrations.get_by_role("button", name="Refresh integration status").tap()
    expect(integrations.get_by_role("status")).to_have_text("Disconnected")
    press("Disconnect simulated hardware")
    expect(hardware).to_have_text("Disconnected")
    touch_page(page, "Spotify")
    expect(main.get_by_text("Hardware: unavailable", exact=True)).to_be_visible()
    main.get_by_role("button", name="Next", exact=True).tap()
    expect(main.get_by_role("heading", name="Paper Antenna", exact=True)).to_be_visible()
    press("Reconnect simulated hardware")
    expect(main.get_by_text("Hardware: available", exact=True)).to_be_visible()
    touch_page(page, "Device Settings")
    expect(hardware).to_have_text("Connected")
    press("Button 1")
    expect_backend_page("home", "Home")

    fixture_page = page.context.new_page()
    try:
        verify_design_tokens(fixture_page, url)
        print("PASS: Design palettes, contrast, target size and state continuity", flush=True)
    finally:
        fixture_page.close()
    fixture_page = page.context.new_page()
    try:
        verify_subviews(fixture_page, url)
        print("PASS: Spotify subview access, gestures, and playback states", flush=True)
    finally:
        fixture_page.close()
    fixture_page = page.context.new_page()
    try:
        verify_lyrics(fixture_page, url)
        print("PASS: Synthetic lyrics timing, scrolling, and accessibility", flush=True)
    finally:
        fixture_page.close()


def expect_live_interruption(page):
    expect(page.get_by_text(LIVE_INTERRUPTION, exact=True)).to_be_visible()


def verify_transport_recovery(page, url):
    sockets = []
    interrupted = False

    def route_dashboard_socket(socket):
        if interrupted:
            socket.close(code=1012)
        else:
            socket.connect_to_server()
            sockets.append(socket)

    page.route_web_socket("**/api/dashboard/updates", route_dashboard_socket)
    page.goto(url)
    main = page.get_by_role("main")
    simulator = page.get_by_role("region", name="Hardware simulator")
    expect(main.get_by_text("Hardware: available", exact=True)).to_be_visible()
    interrupted = True
    sockets[-1].close(code=1012)
    expect_live_interruption(page)

    touch_page(page, "Spotify")
    expect(main.get_by_role("heading", name="Paper Antenna", exact=True)).to_be_visible()
    main.get_by_role("button", name="Next", exact=True).tap()
    expect(main.get_by_role("heading", name="Window Signal", exact=True)).to_be_visible()
    simulator.get_by_role("button", name="Rotate clockwise", exact=True).click()
    history = simulator.get_by_role("list", name="Recent hardware events")
    expect(history.get_by_text("Encoder · Clockwise", exact=True).first).to_be_visible()
    expect(main.get_by_text("Volume 50%", exact=True)).to_be_visible()

    interrupted = False
    expect(main.get_by_text("Volume 55%", exact=True)).to_be_visible()
    expect(main.get_by_text("Hardware: available", exact=True)).to_be_visible()
    expect(page.get_by_text(LIVE_INTERRUPTION, exact=True)).to_have_count(0)
    touch_page(page, "Productivity")
    rgb = simulator.get_by_role("group", name="RGB output")
    rgb.get_by_label("LED 1 colour").fill("#123456")
    rgb.get_by_role("button", name="Set LED 1", exact=True).click()
    expect(rgb.get_by_text("rgb(18, 52, 86)", exact=True)).to_be_visible()


def pause_focus_session_before_restart(page):
    page.get_by_role("tab", name="Focus", exact=True).tap()
    timer = page.get_by_role("region", name="Focus timer")
    duration = timer.get_by_label("Duration (seconds)")
    duration.fill("180")
    timer.get_by_role("button", name="Set duration", exact=True).tap()
    expect(timer.get_by_role("timer")).to_have_text("3:00")
    timer.get_by_role("button", name="Start", exact=True).tap()
    expect(timer.get_by_role("status")).to_have_text("Focusing")
    # Leave the running session and let its backend countdown cross a second boundary.
    touch_page(page, "Home")
    priorities = page.get_by_role("region", name="Today’s priorities")
    expect(priorities.get_by_text("1 of 1 complete · 0 open")).to_be_visible()
    expect(page.get_by_role("region", name="Next event")).to_be_visible()
    touch_page(page, "Productivity")
    expect(timer.get_by_role("status")).to_have_text("Focusing")
    expect(timer.get_by_role("timer")).not_to_have_text("3:00")
    timer.get_by_role("button", name="Pause", exact=True).tap()
    expect(timer.get_by_role("status")).to_have_text("Paused")
    expect(duration).to_have_value("180")


def verify_live_restart(page):
    main = page.get_by_role("main")
    simulator = page.get_by_role("region", name="Hardware simulator")
    history = simulator.get_by_role("list", name="Recent hardware events")
    expect_active(page, "Home")
    expect(page.get_by_text(LIVE_INTERRUPTION, exact=True)).to_have_count(0)
    expect(main.get_by_text("Backend: healthy", exact=True)).to_be_visible()
    expect(main.get_by_text("Hardware: available", exact=True)).to_be_visible()
    expect(main.get_by_text("1 open task · 1 completed", exact=True)).to_be_visible()
    expect(history.get_by_role("listitem")).to_have_text(["Hardware connected"])
    rgb = simulator.get_by_role("group", name="RGB output")
    expect(rgb.get_by_text("Off", exact=True)).to_have_count(3)
    expect(rgb.get_by_text("LED 1 · Override", exact=True)).to_have_count(0)

    simulator.get_by_role("button", name="Button 2", exact=True).click()
    expect_active(page, "Spotify")
    expect(main.get_by_role("heading", name="Window Signal", exact=True)).to_be_visible()
    expect(main.get_by_text("Volume 50%", exact=True)).to_be_visible()
    simulator.get_by_role("button", name="Rotate clockwise", exact=True).click()
    expect(main.get_by_text("Volume 55%", exact=True)).to_be_visible()
    simulator.get_by_role("button", name="Button 1", exact=True).click()
    expect_active(page, "Home")
    expect(history.get_by_text("Button 2 · Pressed", exact=True)).to_have_count(1)
    expect(history.get_by_text("Encoder · Clockwise", exact=True)).to_have_count(1)

    # Reopen playback after the Home input was processed to check the final volume.
    touch_page(page, "Spotify")
    expect(main.get_by_text("Volume 55%", exact=True)).to_be_visible()
    touch_page(page, "Productivity")
    timer = main.get_by_role("region", name="Focus timer")
    expect(timer.get_by_role("status")).to_have_text("Ready")
    expect(timer.get_by_label("Duration (seconds)")).to_have_value("1500")
    expect(timer.get_by_role("timer")).to_have_text("25:00")
    expect(timer.get_by_role("button", name="Start", exact=True)).to_be_enabled()
    main.get_by_role("tab", name="Tasks", exact=True).tap()
    verify_task_rows(main.get_by_role("region", name="Tasks", exact=True))


def task_row(tasks, title):
    return tasks.get_by_role("listitem").filter(has_text=title)


def verify_task_rows(tasks):
    expect(tasks.get_by_role("listitem")).to_have_count(2)
    expect(task_row(tasks, OPEN_TASK).get_by_role("button", name=f"Complete {OPEN_TASK}")).to_be_visible()
    expect(task_row(tasks, COMPLETED_TASK).get_by_text("Completed", exact=True)).to_be_visible()


def create_tasks(page):
    tasks_tab = page.get_by_role("tab", name="Tasks", exact=True)
    tasks_tab.tap()
    tasks = page.get_by_role("region", name="Tasks", exact=True)
    expect(tasks.get_by_text("No tasks yet.", exact=True)).to_be_visible()
    expect_controls_fit(page, tasks)
    title_input = tasks.get_by_label("Task title")
    for title in (OPEN_TASK, COMPLETED_TASK):
        title_input.fill(title)
        tasks.get_by_role("button", name="Add task", exact=True).tap()
        expect(tasks.get_by_text(title, exact=True)).to_be_visible()

    page.get_by_role("tab", name="Priorities", exact=True).tap()
    expect(page.get_by_text("No priorities today.", exact=True)).to_be_visible()
    priority_task = page.get_by_label("Task to prioritise")
    for title in (OPEN_TASK, COMPLETED_TASK):
        priority_task.select_option(label=title)
        page.get_by_role("button", name="Add priority", exact=True).tap()
        expect(page.get_by_role("heading", name=title, exact=True)).to_be_visible()
    page.get_by_role("button", name=f"Remove priority for {OPEN_TASK}", exact=True).tap()
    expect(page.get_by_role("heading", name=OPEN_TASK, exact=True)).to_have_count(0)

    tasks_tab.tap()
    task_row(tasks, COMPLETED_TASK).get_by_role("button", name=f"Complete {COMPLETED_TASK}").tap()
    verify_task_rows(tasks)
    expect_controls_fit(page, tasks)


def verify_persisted_tasks(page, url):
    page.goto(url, timeout=15_000)
    # The restart scenario leaves the shared backend on Productivity.
    expect_active(page, "Productivity")
    expect(page.get_by_role("main").get_by_text("Hardware: available", exact=True)).to_be_visible()
    touch_page(page, "Home")
    expect(page.get_by_text("Backend: healthy", exact=True)).to_be_visible()
    expect(page.get_by_text("1 open task · 1 completed", exact=True)).to_be_visible()
    expect(page.get_by_role("region", name="Today’s priorities").get_by_text("1 of 1 complete · 0 open")).to_be_visible()
    touch_page(page, "Productivity")
    page.get_by_role("tab", name="Priorities", exact=True).tap()
    priority = page.get_by_role("listitem").filter(has_text=COMPLETED_TASK)
    expect(priority.get_by_text("Completed", exact=True)).to_be_visible()
    page.get_by_role("tab", name="Tasks", exact=True).tap()
    tasks = page.get_by_role("region", name="Tasks", exact=True)
    verify_task_rows(tasks)
    expect_controls_fit(page, tasks)
