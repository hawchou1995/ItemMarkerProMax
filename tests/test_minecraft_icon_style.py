"""Style/consistency gate for the selected Minecraft sprite set (1.1.1).

Replaces the old backplate-cleanup test: with hand-authoritative Qwen sprites there is
no plate to remove any more, so this asserts the pixel-art contract instead:

* exactly the 43 designs declared in ``scripts/icon-designs.json``,
* 256x256 RGBA, binary alpha, transparent corners,
* every drawn block aligned to the 8px logical pixel grid and inside the 28-cell area,
* shared family sprites colourless on the neutral ramp (safe for runtime tint),
* independent designs capped at 14 colours; shared sprites use the accepted 10-step grey ramp,
* 66 definitions mapped onto those 43 files, families sharing one file,
  independent designs running a white tint,
* selected attempt hashes and pixel-gate results cover all 43; exact prompts are checked only when retained.

Run: python -m unittest discover -s tests -p 'test_minecraft_icon_style.py' -v
"""
from __future__ import annotations

import importlib.util
import json
import unittest
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
DESIGN_SPEC = ROOT / "scripts" / "icon-designs.json"
DEFINITIONS = ROOT / "Settings" / "ItemInLevelMarkerDefinitions.json"
PACKAGE_DEFINITIONS = ROOT / "Thunderstore" / "BepInEx" / "plugins" / "ItemMarkerProMax" / "Settings" / "ItemInLevelMarkerDefinitions.json"
ICON_DIR = ROOT / "Assets" / "icons" / "Minecraft"
REPORTS = ROOT / "reports" / "icon-themes"
RECONCILIATION = REPORTS / "FINAL-43-ICON-RECONCILIATION-20261029.json"

FINAL_SIZE = 256
CELL = 8
GRID = FINAL_SIZE // CELL
CONTENT_CELLS = 28
EDGE_MARGIN = (GRID - CONTENT_CELLS) // 2 * CELL
NEUTRAL_RAMP = (58, 88, 112, 138, 164, 186, 200, 222, 240, 255)
MAX_COLORS_COLOR_ART = 14


def load_spec() -> dict:
    return json.loads(DESIGN_SPEC.read_text(encoding="utf-8"))


def load_definitions() -> dict:
    return json.loads(DEFINITIONS.read_text(encoding="utf-8-sig"))


def colour_hex(colour: dict) -> str:
    return "".join(f"{round(colour[channel] * 255):02X}" for channel in ("R", "G", "B"))


class MinecraftIconStyle(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.spec = load_spec()
        cls.designs = {design["designId"]: design for design in cls.spec["designs"]}
        cls.definitions = load_definitions()

    # ------------------------------------------------------------- design set
    def test_design_catalogue(self) -> None:
        self.assertEqual(len(self.designs), 43, "43 designs are declared")
        neutral = [d for d in self.designs.values() if d["neutral"]]
        coloured = [d for d in self.designs.values() if not d["neutral"]]
        self.assertEqual(len(neutral), 7, "seven shared families stay colourless for runtime tint")
        self.assertEqual(len(coloured), 36, "36 independent designs use Minecraft material colours")
        members = [item for design in self.designs.values() for item in design["memberItemIds"]]
        self.assertEqual(len(members), 66, "the designs cover all 66 definitions exactly once")
        self.assertEqual(len(set(members)), 66, "no item is claimed by two designs")
        for design in coloured:
            self.assertTrue(design.get("material"), f"{design['designId']} declares its material colours")
        for design in self.designs.values():
            with self.subTest(design=design["designId"]):
                self.assertTrue(design.get("iconFile"), "every design names its runtime sprite")
                self.assertGreater(int(design["seed"]), 0, "every design records the seed it was rendered with")
                self.assertTrue(design.get("subject"), "every design records the subject it was asked for")

    # ------------------------------------------------------------- sprite gate
    def test_sprite_files(self) -> None:
        expected = {design["iconFile"] for design in self.designs.values()}
        present = {path.name for path in ICON_DIR.glob("*.png")}
        self.assertEqual(present, expected, "the icon folder holds exactly the 43 design sprites")
        hashes = set()
        for name in sorted(expected):
            path = ICON_DIR / name
            with Image.open(path) as opened:
                image = opened.convert("RGBA")
            with self.subTest(sprite=name):
                self.assertEqual(image.size, (FINAL_SIZE, FINAL_SIZE))
                alpha = image.getchannel("A")
                levels = {value for value, count in enumerate(alpha.histogram()) if count}
                self.assertTrue(levels <= {0, 255}, f"alpha must be binary, got {sorted(levels)[:6]}")
                for point in ((0, 0), (FINAL_SIZE - 1, 0), (0, FINAL_SIZE - 1), (FINAL_SIZE - 1, FINAL_SIZE - 1)):
                    self.assertEqual(alpha.getpixel(point), 0, "corners stay transparent")
                bounds = alpha.getbbox()
                self.assertIsNotNone(bounds)
                self.assertGreaterEqual(bounds[0], EDGE_MARGIN, "content respects the transparent margin")
                self.assertGreaterEqual(bounds[1], EDGE_MARGIN, "content respects the transparent margin")
                self.assertLessEqual(bounds[2], FINAL_SIZE - EDGE_MARGIN, "no full-bleed band (plate/frame)")
                self.assertLessEqual(bounds[3], FINAL_SIZE - EDGE_MARGIN, "no full-bleed band (plate/frame)")

                pixels = image.load()
                colours = set()
                for by in range(0, FINAL_SIZE, CELL):
                    for bx in range(0, FINAL_SIZE, CELL):
                        first = pixels[bx, by]
                        for y in range(by, by + CELL):
                            for x in range(bx, bx + CELL):
                                self.assertEqual(pixels[x, y], first,
                                                 f"pixel ({x},{y}) breaks the {CELL}px logical grid")
                        if first[3]:
                            colours.add(first[:3])
                design = next(d for d in self.designs.values() if d["iconFile"] == name)
                limit = len(NEUTRAL_RAMP) if design["neutral"] else MAX_COLORS_COLOR_ART
                self.assertLessEqual(len(colours), limit, f"{name} uses {len(colours)} colours (limit {limit})")
                if design["neutral"]:
                    for red, green, blue in colours:
                        self.assertLessEqual(max(red, green, blue) - min(red, green, blue), 2,
                                             f"{name} must be colourless for clean tinting")
                        self.assertIn(red, NEUTRAL_RAMP, f"{name} must stay on the neutral ramp")
                hashes.add(path.read_bytes())
        self.assertEqual(len(hashes), len(expected), "every design sprite is a distinct asset")

    # ------------------------------------------------------------- definitions
    def test_definition_mapping(self) -> None:
        self.assertEqual(len(self.definitions), 66, "66 resource definitions")
        package_definitions = json.loads(PACKAGE_DEFINITIONS.read_text(encoding="utf-8-sig"))
        self.assertEqual(package_definitions, self.definitions, "Thunderstore package defaults mirror canonical settings")
        self.assertNotEqual(package_definitions["164"]["CustomIconFileName"], package_definitions["166"]["CustomIconFileName"], "MWP and PortalKey use independent sprites")
        shared_files: dict[str, list[int]] = {}
        for key, definition in self.definitions.items():
            item_id = int(definition.get("ItemID", key))
            with self.subTest(item=item_id):
                self.assertTrue(definition["UseCustomIcon"])
                file_name = definition["CustomIconFileName"]
                self.assertEqual(Path(file_name).name, file_name, "plain file name")
                self.assertTrue((ICON_DIR / file_name).is_file(), f"runtime sprite exists: {file_name}")
                design = next(d for d in self.designs.values() if item_id in d["memberItemIds"])
                if design["neutral"]:
                    self.assertEqual(file_name, design["iconFile"], "family members share the family sprite")
                    shared_files.setdefault(file_name, []).append(item_id)
                    self.assertNotEqual(colour_hex(definition["Color"]), "FFFFFF",
                                        "shared family members keep a tint (never white)")
                else:
                    self.assertEqual(file_name, design["iconFile"], "independent design uses its own sprite")
                    self.assertEqual(colour_hex(definition["Color"]), "FFFFFF",
                                     "independent designs run a white tint so material colours stay clean")
        self.assertEqual(len(shared_files), 7, "seven shared family sprites are referenced")
        for file_name, item_ids in shared_files.items():
            with self.subTest(family=file_name):
                design = next(d for d in self.designs.values() if d["iconFile"] == file_name)
                self.assertCountEqual(item_ids, design["memberItemIds"], "family membership matches the plan")
        tints = {int(key): colour_hex(value["Color"]) for key, value in self.definitions.items()}
        for file_name, item_ids in shared_files.items():
            hues = {tints[item_id] for item_id in item_ids}
            with self.subTest(family=file_name, hues=len(hues)):
                self.assertGreaterEqual(len(hues), 1)
                self.assertTrue(all(len(hue) == 6 for hue in hues))

    def test_hsu_members_share_their_group_colour(self) -> None:
        """HSU keeps exactly two colours: four NEONATE and three IMPRINTED members (never split)."""
        script = ROOT / "scripts" / "SharedItemIconFamilies.py"
        spec = importlib.util.spec_from_file_location("shared_families_hsu", script)
        module = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(module)
        greens = {137: module.TINT_HEX[137], 141: module.TINT_HEX[141],
                   143: module.TINT_HEX[143], 170: module.TINT_HEX[170]}
        browns = {145: module.TINT_HEX[145], 175: module.TINT_HEX[175], 177: module.TINT_HEX[177]}
        self.assertEqual(len(set(greens.values())), 1, "the four NEONATE HSU members share one colour")
        self.assertEqual(len(set(browns.values())), 1, "the three IMPRINTED HSU members share one colour")
        green, brown = next(iter(greens.values())), next(iter(browns.values()))
        self.assertNotEqual(green, brown, "the two HSU groups must stay distinguishable")
        self.assertEqual(green, "2FD79C", "NEONATE HSU colour is pinned")
        self.assertEqual(brown, "B84A14", "IMPRINTED HSU colour is pinned")
        shipped = {}
        for key, value in self.definitions.items():
            item = int(value.get("ItemID", key))
            if item in list(greens) + list(browns):
                c = value["Color"]
                shipped[item] = "".join(f"{round(c[ch] * 255):02X}" for ch in ("R", "G", "B"))
        self.assertEqual(shipped, {**greens, **browns}, "Settings Color and TINT_HEX must agree for HSU")
    # ---------------------------------------------------------------- reports
    def test_reports_and_evidence(self) -> None:
        manifest = json.loads((REPORTS / "icon-manifest.json").read_text(encoding="utf-8"))
        self.assertEqual(manifest["model"], "Qwen-Image-2.1")
        self.assertEqual(len(manifest["designs"]), 43, "manifest lists 43 designs")
        self.assertEqual(len(manifest["themes"]["Minecraft"]), 66, "manifest maps 66 items")
        self.assertEqual(len(manifest["sharedFamilies"]["Minecraft"]), 7, "manifest lists 7 families")
        reconciliation = json.loads(RECONCILIATION.read_text(encoding="utf-8"))
        selected = {row["designId"]: row for row in reconciliation["current43"]}
        evidence = json.loads((REPORTS / "qwen-generation-evidence.json").read_text(encoding="utf-8"))
        evidence_by_id = {row["designId"]: row for row in evidence["designs"]}
        self.assertEqual(set(evidence_by_id), set(selected), "evidence covers the final selected set")
        for design_id, row in evidence_by_id.items():
            accepted = selected[design_id]
            with self.subTest(design=design_id):
                self.assertEqual(row["selectedAttempt"], accepted["selectedAttempt"])
                self.assertEqual(row["selectedVisualVerdict"], accepted["verdict"])
                self.assertTrue(row["gatePass"], "selected attempt passed the unchanged pixel gate")
                self.assertEqual(row["rawSha256"].lower(), accepted["selectedRawSha256"].lower())
                self.assertEqual(len(row["postSha256"]), 64)
                self.assertEqual(len(row["gridSha256"]), 64)
                self.assertGreater(int(row["seed"]), 0)
                if row["promptProvenance"] == "retained":
                    self.assertTrue(row["promptId"])
                    self.assertIn("Minecraft", row["prompt"])
                else:
                    self.assertEqual(row["promptProvenance"], "not-retained")
                    self.assertIsNone(row["promptId"])
                    self.assertIsNone(row["prompt"])
        csv_rows = (REPORTS / "icon-map.csv").read_text(encoding="utf-8-sig").strip().splitlines()
        self.assertEqual(len(csv_rows) - 1, 66, "icon map CSV holds 66 item rows")

    # ------------------------------------------------------- runtime tint contract
    def test_runtime_tint_contract(self) -> None:
        """Every mapped item keeps the tint the game multiplies, and same-tint families stay same.

        Locks the 2026-10-26 retune of the gold/brown keycards (D6A72C -> FFC24D, A86A43 -> 8A5A3B)
        and the deliberate "no colour difference -> same appearance" groups, so a later edit
        cannot silently drop a mapping or re-introduce two indistinguishable near-browns.
        """
        script = ROOT / "scripts" / "SharedItemIconFamilies.py"
        spec = importlib.util.spec_from_file_location("shared_families_under_test", script)
        module = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(module)
        tints = module.TINT_HEX

        family_ids = [item for design in self.designs.values() if design["neutral"]
                      for item in design["memberItemIds"]]
        self.assertEqual(len(family_ids), 30, "30 of the 66 items belong to shared families")
        for item_id in family_ids:
            with self.subTest(item=item_id):
                self.assertIn(item_id, tints, "every shared-family item keeps an explicit runtime tint")
                self.assertEqual(len(tints[item_id]), 6)
                self.assertNotEqual(tints[item_id].upper(), "FFFFFF")

        keycards = self.designs["keycard"]["memberItemIds"]
        self.assertEqual(len({tints[i] for i in keycards}), 11,
                         "11 keycards stay pairwise distinguishable by colour")
        self.assertEqual(tints[93], "FFC24D", "gold keycard reads as gold")
        self.assertEqual(tints[94], "8A5A3B", "brown keycard reads as brown")
        gold = tuple(int(tints[93][i:i + 2], 16) for i in (0, 2, 4))
        brown = tuple(int(tints[94][i:i + 2], 16) for i in (0, 2, 4))
        self.assertGreaterEqual(abs(gold[1] - brown[1]) + abs(gold[0] - brown[0]), 60,
                                "gold and brown keycards differ enough to be told apart")

        same_tint_groups = {
            (147, 180): "hard drive and its interactable variant",
            (151, 181): "data sphere and R8B4",
            (171, 172): "memory stick and interactable variant",
        }
        for group, label in same_tint_groups.items():
            with self.subTest(group=label):
                self.assertEqual(len({tints[i] for i in group}), 1,
                                 f"{label} intentionally share one runtime colour")

        independent = {
            101: "101_AmmoPackWeapon.png",
            127: "127_AmmoPackTool.png",
            164: "164_Carry_MWP.png",
            166: "166_Carry_PortalKey.png",
        }
        for item_id, file_name in independent.items():
            with self.subTest(independent_item=item_id):
                definition = self.definitions[str(item_id)]
                self.assertEqual(definition["CustomIconFileName"], file_name)
                self.assertEqual(colour_hex(definition["Color"]), "FFFFFF")
                self.assertNotIn(item_id, tints, "independent material-coloured sprites do not use family tint")
if __name__ == "__main__":
    unittest.main()
