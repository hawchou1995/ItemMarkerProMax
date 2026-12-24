"""Shared silhouettes, per-item tints and the Minecraft sprite style gate.

Single source of truth for the selected 1.1.1 icon set:

* ``scripts/icon-designs.json`` holds the 43 designs (prompt, seed, anchor, members).
* Seven of them are shared families: one neutral grey sprite per family, the variant
  hue comes from the item's existing ``Color`` setting (``ItemMarkerBase.SetColor``
  multiplies the sprite, so the art must stay colourless to avoid dirty tinting).
* The other 36 designs are independent sprites drawn in real Minecraft material
  colours; those items run with a white ``Color`` so the multiply is a no-op.

Only ``Color`` values of the 36 independent items change to white. Every shared
family keeps the exact hue it already had.
"""
from __future__ import annotations

import json
import math
from pathlib import Path
from typing import Any

from PIL import Image, ImageChops, ImageDraw, ImageFont

THEMES = ("Minecraft",)
DESIGN_SPEC_PATH = Path(__file__).resolve().parent / "icon-designs.json"

FINAL_SIZE = 256
GRID = 32
CELL = FINAL_SIZE // GRID          # 8 px per logical pixel
CONTENT_CELLS = 28                 # drawing area, 2-cell transparent margin
NEUTRAL_RAMP = (58, 88, 112, 138, 164, 186, 200, 222, 240, 255)
MAX_COLORS_COLOR_ART = 14
EDGE_MARGIN_PX = (GRID - CONTENT_CELLS) // 2 * CELL   # 16 px

FAMILIES: dict[str, dict[str, Any]] = {
    "Keycards": {
        "designId": "keycard",
        "fileName": "Shared_Keycard.png",
        "itemIds": [27, 85, 86, 87, 88, 89, 90, 91, 92, 93, 94],
    },
    "GlowSticks": {
        "designId": "glowstick",
        "fileName": "Shared_GlowStick.png",
        "itemIds": [114, 130, 167, 174],
    },
    "CultureVessels": {
        "designId": "hsu",
        "fileName": "Shared_HSU.png",
        "itemIds": [137, 141, 143, 145, 170, 175, 177],
    },
    "CargoCrates": {
        "designId": "cargocrate",
        "fileName": "Shared_CargoCrate.png",
        "itemIds": [138, 176],
    },
    "HardDrives": {
        "designId": "harddrive",
        "fileName": "Shared_HardDrive.png",
        "itemIds": [147, 180],
    },
    "DataSpheres": {
        "designId": "datasphere",
        "fileName": "Shared_DataSphere.png",
        "itemIds": [151, 181],
    },
    "MemorySticks": {
        "designId": "memstick",
        "fileName": "Shared_MemoryStick.png",
        "itemIds": [171, 172],
    },
}

# Unchanged from 1.1.3: these are the hues the game already showed for the shared
# families. Never edited here - the neutral sprite inherits them at runtime.
TINT_HEX: dict[int, str] = {
    27: "FF4D5A", 85: "4C9AFF", 86: "2DBE74", 87: "FFD740", 88: "E8EDF2",
    89: "59636F", 90: "9AA2AB", 91: "FF8A3D", 92: "A979FF",
    # retuned 2026-10-26 after the qwen3-vl-plus tint review: D6A72C read as olive/earth and
    # A86A43 read as red-brown, so the gold and brown keycards failed "colour matches its name"
    # and stayed too close to each other. Gold is now a true gold, brown a neutral leather brown.
    93: "FFC24D", 94: "8A5A3B",
    114: "37D67A", 130: "F14E59", 167: "FF8C32", 174: "FFD43B",
    137: "2FD79C", 141: "2FD79C", 143: "2FD79C", 145: "B84A14", 170: "2FD79C", 175: "B84A14", 177: "B84A14",
    138: "038300", 176: "B5B5B5",
    147: "7719FF", 180: "7719FF",
    151: "5C2A86", 181: "5C2A86",
    171: "7719FF", 172: "7719FF",
}
WHITE_TINT = "FFFFFF"


def load_designs(path: Path | None = None) -> dict[str, dict[str, Any]]:
    """Return the 43 design records keyed by designId."""
    spec = json.loads(Path(path or DESIGN_SPEC_PATH).read_text(encoding="utf-8"))
    return {design["designId"]: design for design in spec["designs"]}


def load_design_spec(path: Path | None = None) -> dict[str, Any]:
    return json.loads(Path(path or DESIGN_SPEC_PATH).read_text(encoding="utf-8"))


def family_for_item(item_id: int) -> str | None:
    for family_name, family in FAMILIES.items():
        if item_id in family["itemIds"]:
            return family_name
    return None


def design_for_item(item_id: int) -> str | None:
    family_name = family_for_item(item_id)
    if family_name:
        return FAMILIES[family_name]["designId"]
    designs = load_designs()
    for design_id, design in designs.items():
        if item_id in design["memberItemIds"]:
            return design_id
    return None


def family_icon_filename(item_id: int, fallback: str) -> str:
    family_name = family_for_item(item_id)
    return FAMILIES[family_name]["fileName"] if family_name else fallback


def runtime_icon_filename(item_id: int, fallback: str) -> str:
    family_name = family_for_item(item_id)
    if family_name:
        return FAMILIES[family_name]["fileName"]
    design = load_designs().get(design_for_item(item_id) or "")
    return design["iconFile"] if design else fallback


def _rgb(hex_color: str) -> tuple[int, int, int]:
    value = hex_color.lstrip("#")
    if len(value) != 6:
        raise ValueError(f"Expected six-digit RGB tint, got {hex_color!r}")
    return tuple(int(value[index:index + 2], 16) for index in (0, 2, 4))


def _definition_color(hex_color: str) -> dict[str, float]:
    red, green, blue = _rgb(hex_color)
    return {
        "R": round(red / 255.0, 6),
        "G": round(green / 255.0, 6),
        "B": round(blue / 255.0, 6),
        "A": 1.0,
    }


def apply_family_configuration(definitions: dict[str, dict[str, Any]]) -> None:
    """Point every item at its runtime sprite and set the multiply colour.

    Shared family members keep their historic tint (neutral art + multiply).
    Independent designs run white so the Minecraft material colours stay clean.
    """
    designs = load_designs()
    known = {design_id: design for design_id, design in designs.items()}
    for key, definition in definitions.items():
        item_id = int(definition.get("ItemID", key))
        design_id = design_for_item(item_id)
        if design_id is None or design_id not in known:
            raise KeyError(f"Item {item_id} has no icon design in icon-designs.json")
        definition["UseCustomIcon"] = True
        definition["CustomIconFileName"] = runtime_icon_filename(item_id, known[design_id]["iconFile"])
        family_name = family_for_item(item_id)
        definition["Color"] = _definition_color(TINT_HEX[item_id] if family_name else WHITE_TINT)


def _sha256(path: Path) -> str:
    import hashlib

    return hashlib.sha256(Path(path).read_bytes()).hexdigest().upper()


def _neutral_icon(source_path: Path) -> Image.Image:
    """Assert the shared sprite really is colourless and return it as RGBA."""
    with Image.open(source_path) as opened:
        rgba = opened.convert("RGBA")
    if rgba.size != (FINAL_SIZE, FINAL_SIZE):
        raise ValueError(f"Shared source must be {FINAL_SIZE}x{FINAL_SIZE}: {source_path} has {rgba.size}")
    alpha = rgba.getchannel("A")
    if any(alpha.getpixel(point) != 0 for point in ((0, 0), (255, 0), (0, 255), (255, 255))):
        raise ValueError(f"Shared source corners must be transparent: {source_path}")
    red, green, blue = rgba.split()[:3]
    # Chroma is max(r,g,b) - min(r,g,b) per pixel. A chained ImageChops.difference is NOT that:
    # for a grey pixel r=g=b=226 it evaluates to 226, so every valid neutral sprite was rejected.
    highest = ImageChops.lighter(ImageChops.lighter(red, green), blue)
    lowest = ImageChops.darker(ImageChops.darker(red, green), blue)
    spread = ImageChops.subtract(highest, lowest)
    if spread.getextrema()[1] > 6:
        raise ValueError(f"Shared sprite is not neutral: {source_path} (colour spread {spread.getextrema()[1]})")
    return rgba


def _tint_icon(neutral: Image.Image, hex_color: str) -> Image.Image:
    """Offline replica of SpriteRenderer.color multiplication."""
    red, green, blue = _rgb(hex_color)
    luminance = neutral.getchannel("R")
    channels = [
        ImageChops.multiply(luminance, Image.new("L", neutral.size, channel))
        for channel in (red, green, blue)
    ]
    return Image.merge("RGBA", (*channels, neutral.getchannel("A")))


def _font(size: int, bold: bool = False):
    candidate = r"C:\Windows\Fonts\segoeuib.ttf" if bold else r"C:\Windows\Fonts\segoeui.ttf"
    try:
        return ImageFont.truetype(candidate, size=size)
    except OSError:
        return ImageFont.load_default()


def build_shared_family_assets(
    project_root: Path,
    definitions: dict[str, dict[str, Any]],
    records_by_theme: dict[str, list[dict[str, Any]]] | None = None,
) -> dict[str, list[dict[str, Any]]]:
    """Validate shared family sprites, write per-variant tint previews, return manifest rows."""
    root = Path(project_root).resolve()
    definitions_by_id = {int(definition.get("ItemID", key)): definition for key, definition in definitions.items()}
    records_by_theme = records_by_theme or {}
    report_root = root / "reports" / "icon-themes"
    preview_root = report_root / "family-previews"
    family_manifest: dict[str, list[dict[str, Any]]] = {}

    for theme in THEMES:
        theme_dir = root / "Assets" / "icons" / theme
        records = records_by_theme.get(theme, [])
        record_by_design = {record["designId"]: record for record in records}
        theme_families: list[dict[str, Any]] = []

        for family_name, family in FAMILIES.items():
            shared_path = theme_dir / family["fileName"]
            if not shared_path.is_file():
                raise FileNotFoundError(f"Shared {family_name} sprite missing: {shared_path}")
            neutral = _neutral_icon(shared_path)
            family_record = {
                "family": family_name,
                "designId": family["designId"],
                "fileName": family["fileName"],
                "memberItemIds": list(family["itemIds"]),
                "sha256": _sha256(shared_path),
                "tintSource": "ItemInLevelMarkerDefinitions.json Color (unchanged hue)",
                "silhouetteRule": "one colourless RGBA sprite per family; runtime Color supplies the hue",
            }
            theme_families.append(family_record)

            previews: dict[int, str] = {}
            for item_id in family["itemIds"]:
                tint = TINT_HEX[item_id]
                preview_path = preview_root / theme / f"{item_id:03d}.png"
                preview_path.parent.mkdir(parents=True, exist_ok=True)
                _tint_icon(neutral, tint).save(preview_path, format="PNG", optimize=True)
                previews[item_id] = tint
                record = record_by_design.get(family["designId"])
                if record is not None and "familyPreviews" not in record:
                    record["familyPreviews"] = {}
                if record is not None:
                    record["familyPreviews"][item_id] = f"family-previews/{theme}/{item_id:03d}.png"
            family_record["tintPreviews"] = previews

        for record in records:
            design_id = record["designId"]
            if design_id not in {family["designId"] for family in FAMILIES.values()}:
                record["runtimeFamily"] = None
                record["runtimeTintHex"] = WHITE_TINT
        family_manifest[theme] = theme_families

    for theme in THEMES:
        _build_color_preview(root, definitions_by_id, theme)
    return family_manifest


def _build_color_preview(root: Path, definitions_by_id: dict[int, dict[str, Any]], theme: str) -> None:
    """One block per shared family, one tile per member variant, tinted exactly as in game."""
    columns = 6
    tile_w, tile_h, margin = 178, 150, 24
    header_h = 74
    rows_per_family = {name: max(1, math.ceil(len(family["itemIds"]) / columns)) for name, family in FAMILIES.items()}
    section_gap = 46
    height = header_h + sum(rows * tile_h + section_gap for rows in rows_per_family.values()) + margin
    width = columns * tile_w + 2 * margin
    canvas = Image.new("RGB", (width, height), (14, 20, 26))
    draw = ImageDraw.Draw(canvas)
    draw.text((margin, 18), "Minecraft 1.1.1 · shared family sprites · runtime tint preview",
              font=_font(22, True), fill=(235, 240, 243))
    draw.text((margin, 48), "one colourless sprite per family; each tile is that sprite multiplied by the item's unchanged Color",
              font=_font(13), fill=(150, 164, 173))
    y_start = header_h
    theme_dir = root / "Assets" / "icons" / theme
    for family_name, family in FAMILIES.items():
        draw.text((margin, y_start - 24), f"{family_name} · {family['fileName']}", font=_font(17, True), fill=(179, 193, 202))
        with Image.open(theme_dir / family["fileName"]) as opened:
            neutral = opened.convert("RGBA")
        for index, item_id in enumerate(family["itemIds"]):
            col, row = index % columns, index // columns
            x = margin + col * tile_w
            y = y_start + row * tile_h
            definition = definitions_by_id[item_id]
            tint = TINT_HEX[item_id]
            tinted = _tint_icon(neutral, tint)
            tinted.thumbnail((96, 96), Image.Resampling.NEAREST)
            icon_x, icon_y = x + (tile_w - tinted.width) // 2, y + 4
            for checker_y in range(icon_y, icon_y + 96, 12):
                for checker_x in range(icon_x, icon_x + 96, 12):
                    color = (42, 48, 54) if ((checker_x - icon_x) // 12 + (checker_y - icon_y) // 12) % 2 == 0 else (63, 69, 75)
                    draw.rectangle((checker_x, checker_y, checker_x + 11, checker_y + 11), fill=color)
            canvas.paste(tinted, (icon_x, icon_y), tinted)
            title = str(definition.get("PublicName") or item_id)
            if len(title) > 22:
                title = title[:21] + "…"
            draw.text((x + 12, y + 108), title, font=_font(12, True), fill=(230, 235, 238))
            draw.text((x + 12, y + 128), f"{item_id:03d} · #{tint}", font=_font(10), fill=(146, 161, 170))
        y_start += rows_per_family[family_name] * tile_h + section_gap
    destination = root / "reports" / "icon-themes" / "family-color-preview-Minecraft.png"
    destination.parent.mkdir(parents=True, exist_ok=True)
    canvas.save(destination, format="PNG", optimize=True)


def audit_minecraft_assets(project_root: Path) -> list[dict[str, Any]]:
    """Style gate for the final sprite set: pixel-art grid, binary alpha, no plate, no stray colour."""
    root = Path(project_root).resolve()
    designs = load_designs()
    spec = load_design_spec()
    expected = {design["iconFile"] for design in designs.values()}
    icon_dir = root / "Assets" / "icons" / "Minecraft"
    files = sorted(icon_dir.glob("*.png"))
    if len(files) != len(expected):
        raise ValueError(f"Minecraft icon set must contain {len(expected)} design sprites, found {len(files)}")
    present = {path.name for path in files}
    if present != expected:
        raise ValueError(f"Unexpected sprite set. missing={sorted(expected - present)} extra={sorted(present - expected)}")

    report: list[dict[str, Any]] = []
    for path in files:
        design = next(design for design in designs.values() if design["iconFile"] == path.name)
        with Image.open(path) as opened:
            rgba = opened.convert("RGBA")
        if rgba.size != (FINAL_SIZE, FINAL_SIZE):
            raise ValueError(f"Minecraft sprite must be {FINAL_SIZE}x{FINAL_SIZE}: {path.name} has {rgba.size}")
        alpha = rgba.getchannel("A")
        levels = {value for value, count in enumerate(alpha.histogram()) if count}
        if not levels <= {0, 255}:
            raise ValueError(f"Sprite alpha must be binary: {path.name} has levels {sorted(levels)[:8]}")
        if any(alpha.getpixel(point) != 0 for point in ((0, 0), (255, 0), (0, 255), (255, 255))):
            raise ValueError(f"Sprite corners must be transparent: {path.name}")
        bounds = alpha.getbbox()
        if bounds is None:
            raise ValueError(f"Sprite is empty: {path.name}")
        if bounds[0] < EDGE_MARGIN_PX or bounds[1] < EDGE_MARGIN_PX or \
           bounds[2] > FINAL_SIZE - EDGE_MARGIN_PX or bounds[3] > FINAL_SIZE - EDGE_MARGIN_PX:
            raise ValueError(f"Sprite violates the {CONTENT_CELLS}-cell drawing area (plate/frame suspect): {path.name} bounds={bounds}")

        pixels = rgba.load()
        blocks = set()
        for by in range(0, FINAL_SIZE, CELL):
            for bx in range(0, FINAL_SIZE, CELL):
                first = pixels[bx, by]
                for y in range(by, by + CELL):
                    for x in range(bx, bx + CELL):
                        if pixels[x, y] != first:
                            raise ValueError(f"Sprite is not aligned to the {CELL}px logical grid at ({x},{y}): {path.name}")
                if first[3]:
                    blocks.add((first[0], first[1], first[2]))
        colors = len(blocks)
        limit = len(NEUTRAL_RAMP) if design["neutral"] else MAX_COLORS_COLOR_ART
        if colors > limit:
            raise ValueError(f"Sprite uses {colors} colours, above the {limit} limit: {path.name}")
        if design["neutral"]:
            for red, green, blue in blocks:
                if max(red, green, blue) - min(red, green, blue) > 2:
                    raise ValueError(f"Shared family sprite contains colour #{red:02X}{green:02X}{blue:02X}: {path.name}")
                if red not in NEUTRAL_RAMP:
                    raise ValueError(f"Shared family sprite uses level {red} outside the neutral ramp: {path.name}")
        report.append({
            "file": path.name,
            "designId": design["designId"],
            "neutral": bool(design["neutral"]),
            "blocks": len(blocks),
            "colors": colors,
            "bounds": list(bounds),
            "opaquePercent": round(100 * sum(alpha.histogram()[1:]) / (FINAL_SIZE * FINAL_SIZE), 2),
            "sha256": _sha256(path),
        })
    if len({row["sha256"] for row in report}) != len(report):
        raise ValueError("Duplicate sprite hashes in the Minecraft set")
    _ = spec
    return report


def apply_existing_project(project_root: Path) -> None:
    """Re-apply family/tint policy to the current PNG set without re-running generation."""
    import csv
    from datetime import datetime, timezone

    root = Path(project_root).resolve()
    settings_path = root / "Settings" / "ItemInLevelMarkerDefinitions.json"
    definitions = json.loads(settings_path.read_text(encoding="utf-8-sig"))
    apply_family_configuration(definitions)
    audit = audit_minecraft_assets(root)
    theme_dir = root / "Assets" / "icons" / "Minecraft"
    designs = load_designs()
    records = []
    for design_id, design in designs.items():
        path = theme_dir / design["iconFile"]
        records.append({"designId": design_id, "fileName": design["iconFile"], "path": path, "sha256": _sha256(path)})
    records_by_theme = {"Minecraft": records}
    shared = build_shared_family_assets(root, definitions, records_by_theme)
    settings_path.write_text(json.dumps(definitions, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")

    report_root = root / "reports" / "icon-themes"
    (report_root / "minecraft-icon-audit.json").write_text(json.dumps({
        "theme": "Minecraft",
        "reviewedPngCount": len(audit),
        "designs": len(designs),
        "criteria": [
            f"{FINAL_SIZE}x{FINAL_SIZE} RGBA",
            f"{CELL}px logical grid alignment ({GRID}x{GRID} logical pixels)",
            "binary alpha (0/255) and transparent corners",
            f"content confined to {CONTENT_CELLS} cells (no frame or backplate band)",
            f"shared family sprites colourless and on the neutral ramp {NEUTRAL_RAMP}",
            f"independent sprites at most {MAX_COLORS_COLOR_ART} colours",
        ],
        "icons": audit,
    }, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")

    with (report_root / "icon-map.csv").open("w", newline="", encoding="utf-8-sig") as stream:
        writer = csv.writer(stream)
        writer.writerow(["ItemID", "DataBlockName", "PublicName", "DesignId", "RuntimeIconFileName", "Family", "TintHex", "Design_SHA256"])
        for key, definition in sorted(definitions.items(), key=lambda pair: int(pair[0])):
            item_id = int(definition.get("ItemID", key))
            design_id = design_for_item(item_id)
            family_name = family_for_item(item_id) or ""
            writer.writerow([
                item_id,
                definition["DataBlockName"],
                definition.get("PublicName", ""),
                design_id,
                definition["CustomIconFileName"],
                family_name,
                TINT_HEX[item_id] if family_name else WHITE_TINT,
                _sha256(theme_dir / designs[design_id]["iconFile"]),
            ])
    print(f"ICON_THEME=Minecraft;DESIGNS={len(designs)};SHARED_FAMILIES={len(FAMILIES)}")
    print("AUDITED_ICONS=" + str(len(audit)))
    print("FAMILY_PREVIEW=" + str(report_root / "family-color-preview-Minecraft.png"))
    print("SETTINGS_UPDATED=" + str(settings_path))
    _ = (datetime, timezone, shared)


def main() -> int:
    import argparse

    parser = argparse.ArgumentParser(description="Apply shared silhouettes/tints and audit the Minecraft sprite set.")
    parser.add_argument("--project-root", type=Path, default=Path(__file__).resolve().parents[1])
    args = parser.parse_args()
    apply_existing_project(args.project_root)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
