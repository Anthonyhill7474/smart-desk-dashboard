"""Owner tool: render the design mockups to the PNG references coding agents inspect.

Run on the host after reviewing a mockup change:
    .venv/bin/python scripts/capture_design_references.py
"""

import hashlib
import json
from pathlib import Path

from playwright.sync_api import sync_playwright


DESIGN = Path(__file__).resolve().parents[1] / "docs/design"
SOURCE = DESIGN / "mockups/index.html"
REFERENCES = DESIGN / "references"
THEMES = ("paper", "carbon")
VIEWPORT = {"width": 1024, "height": 600}


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def main():
    screens = (DESIGN / "mockups/screen-ids.txt").read_text().split()
    images = {}
    with sync_playwright() as playwright:
        browser = playwright.chromium.launch(chromium_sandbox=True)
        try:
            page = browser.new_page(viewport=VIEWPORT, device_scale_factor=1, reduced_motion="reduce")
            for theme in THEMES:
                (REFERENCES / theme).mkdir(parents=True, exist_ok=True)
                for screen in screens:
                    page.goto(f"{SOURCE.as_uri()}?screen={screen}&theme={theme}", wait_until="load")
                    # An unknown ID leaves the whole gallery visible instead of failing.
                    if page.locator(f'.mock.show[data-id="{screen}"]').count() != 1:
                        raise RuntimeError(f"Mockup screen not found: {screen}")
                    page.evaluate("document.fonts.ready")
                    name = f"{theme}/{screen}.png"
                    page.screenshot(path=REFERENCES / name, animations="disabled")
                    images[name] = digest(REFERENCES / name)
        finally:
            browser.close()
    for stale in REFERENCES.rglob("*.png"):
        if stale.relative_to(REFERENCES).as_posix() not in images:
            stale.unlink()
    manifest = {"source": {"mockups/index.html": digest(SOURCE)}, "viewport": VIEWPORT, "images": images}
    (REFERENCES / "manifest.json").write_text(json.dumps(manifest, indent=2, sort_keys=True) + "\n")
    print(f"Captured {len(images)} references in {REFERENCES}")


if __name__ == "__main__":
    main()
