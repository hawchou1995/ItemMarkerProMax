from pathlib import Path
import sys
import unittest

from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "scripts"))
from SharedItemIconFamilies import (
    MINECRAFT_BACKPLATE_FILES,
    MINECRAFT_FULL_MAGENTA_SHADOW_FILES,
    MINECRAFT_MAGENTA_SHADOW_FILES,
    _boundary_decoration_mask,
    _is_magenta_shadow,
    _is_purple_shadow,
    remove_minecraft_backplate,
)

class MinecraftIconCleanupTests(unittest.TestCase):
    def open_icon(self, file_name: str) -> Image.Image:
        with Image.open(ROOT / "Assets" / "icons" / "Minecraft" / file_name) as opened:
            return opened.convert("RGBA")

    @staticmethod
    def count_magenta(image: Image.Image) -> int:
        red, green, blue, alpha = (channel.tobytes() for channel in image.split())
        return sum(
            1
            for pixel in zip(red, green, blue, alpha)
            if _is_magenta_shadow(*pixel)
        )
    @staticmethod
    def count_purple(image: Image.Image) -> int:
        red, green, blue, alpha = (channel.tobytes() for channel in image.split())
        return sum(1 for pixel in zip(red, green, blue, alpha) if _is_purple_shadow(*pixel))

    def test_all_reviewed_assets_are_clean_and_idempotent(self) -> None:
        self.assertEqual(len(MINECRAFT_BACKPLATE_FILES), 8)
        self.assertTrue(MINECRAFT_FULL_MAGENTA_SHADOW_FILES <= MINECRAFT_MAGENTA_SHADOW_FILES)
        for file_name in sorted(MINECRAFT_BACKPLATE_FILES):
            with self.subTest(file=file_name):
                original = self.open_icon(file_name)
                cleaned, _ = remove_minecraft_backplate(original, file_name)
                self.assertEqual(cleaned.size, (256, 256))
                self.assertEqual(cleaned.getpixel((0, 0))[3], 0)
                residue, _ = _boundary_decoration_mask(cleaned, file_name in MINECRAFT_MAGENTA_SHADOW_FILES)
                self.assertEqual(residue.histogram()[255], 0)
                repeated, second_removed = remove_minecraft_backplate(cleaned, file_name)
                self.assertEqual(second_removed, 0)
                self.assertEqual(repeated.tobytes(), cleaned.tobytes())

    def test_magenta_item_details_survive_while_pure_shadows_are_removed(self) -> None:
        for file_name in ("087_Pickup_yellowKeyCard.png", "171_Pickup_Memory_Stick.png"):
            with self.subTest(preserved_item_color=file_name):
                cleaned, _ = remove_minecraft_backplate(self.open_icon(file_name), file_name)
                self.assertGreater(self.count_magenta(cleaned), 0)
        for file_name in sorted(MINECRAFT_FULL_MAGENTA_SHADOW_FILES):
            with self.subTest(removed_shadow=file_name):
                cleaned, _ = remove_minecraft_backplate(self.open_icon(file_name), file_name)
                self.assertEqual(self.count_purple(cleaned), 0)
    def test_synthetic_plate_and_edge_shadow_are_removed_without_erasing_chip(self) -> None:
        source = Image.new("RGBA", (256, 256), (0, 0, 0, 0))
        draw = ImageDraw.Draw(source)
        draw.rectangle((40, 20, 215, 235), fill=(250, 250, 250, 255))
        draw.rectangle((70, 30, 195, 225), fill=(236, 210, 20, 255))
        draw.rectangle((110, 45, 145, 54), fill=(140, 0, 120, 255))
        draw.rectangle((205, 30, 214, 230), fill=(140, 0, 150, 255))
        cleaned, removed_percent = remove_minecraft_backplate(source, "087_Pickup_yellowKeyCard.png")
        self.assertGreater(removed_percent, 0)
        self.assertEqual(cleaned.getpixel((120, 50))[3], 255)
        self.assertEqual(cleaned.getpixel((210, 100))[3], 0)
        residue, _ = _boundary_decoration_mask(cleaned, True)
        self.assertEqual(residue.histogram()[255], 0)

    def test_non_candidate_icon_is_unchanged(self) -> None:
        original = self.open_icon("101_AmmoPackWeapon.png")
        cleaned, removed_percent = remove_minecraft_backplate(original, "101_AmmoPackWeapon.png")
        self.assertEqual(removed_percent, 0)
        self.assertEqual(cleaned.tobytes(), original.tobytes())


if __name__ == "__main__":
    unittest.main()
