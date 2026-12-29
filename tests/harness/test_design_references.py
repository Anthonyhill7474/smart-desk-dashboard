import hashlib
import json
import struct
import unittest
from pathlib import Path


DESIGN = Path(__file__).resolve().parents[2] / "docs/design"
REFERENCES = DESIGN / "references"


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


class DesignReferenceTests(unittest.TestCase):
    def setUp(self):
        self.manifest = json.loads((REFERENCES / "manifest.json").read_text())
        screens = (DESIGN / "mockups/screen-ids.txt").read_text().split()
        self.expected = {f"{theme}/{screen}.png" for theme in ("paper", "carbon") for screen in screens}

    def test_every_screen_has_a_full_size_png_in_both_palettes(self):
        actual = {path.relative_to(REFERENCES).as_posix() for path in REFERENCES.rglob("*.png")}
        self.assertEqual(actual, self.expected)
        for name in sorted(actual):
            header = (REFERENCES / name).read_bytes()[:24]
            self.assertEqual(header[:8], b"\x89PNG\r\n\x1a\n", name)
            self.assertEqual(struct.unpack(">II", header[16:24]), (1024, 600), name)

    def test_references_match_the_reviewed_mockups(self):
        for name, expected in self.manifest["source"].items():
            self.assertEqual(digest(DESIGN / name), expected, "Regenerate references: " + name)
        self.assertEqual(self.manifest["images"],
                         {name: digest(REFERENCES / name) for name in self.expected})


if __name__ == "__main__":
    unittest.main()
