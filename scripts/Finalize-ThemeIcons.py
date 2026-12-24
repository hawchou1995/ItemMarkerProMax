#!/usr/bin/env python3
"""Turn the local Qwen-Image-2.1 generations into the 43-sprite Minecraft icon set.

Pipeline (deterministic, no hand drawing, no inpainting):

1. chroma key the flat magenta studio background (border-connected flood fill),
2. keep the largest connected subject, dropping detached specks,
3. crop to the subject bounds,
4. area-average down onto a 32x32 logical pixel grid (content capped at 28 cells),
5. snap colours: 10-step neutral ramp for shared families, a 14-colour median-cut palette
   for the 36 independent designs,
6. binary alpha at 50% cell coverage + nearest-neighbour x8 upscale to 256x256.
"""
from __future__ import annotations

import argparse
import csv
import hashlib
import html
import json
import math
import sys
from datetime import datetime, timezone
from pathlib import Path

from PIL import Image, ImageChops, ImageDraw, ImageFilter, ImageFont

from SharedItemIconFamilies import (
    CELL,
    CONTENT_CELLS,
    FAMILIES,
    FINAL_SIZE,
    GRID,
    MAX_COLORS_COLOR_ART,
    NEUTRAL_RAMP,
    TINT_HEX,
    WHITE_TINT,
    apply_family_configuration,
    audit_minecraft_assets,
    build_shared_family_assets,
    design_for_item,
    family_for_item,
    load_design_spec,
    load_designs,
)

THEMES = ("Minecraft",)
RAW_SIZE = 1024
MIN_COMPONENT_RATIO = 0.003


def sha256(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest().upper()


def font(size: int, bold: bool = False) -> ImageFont.FreeTypeFont | ImageFont.ImageFont:
    candidates = (
        r"C:\Windows\Fonts\segoeuib.ttf" if bold else r"C:\Windows\Fonts\segoeui.ttf",
        r"C:\Windows\Fonts\arialbd.ttf" if bold else r"C:\Windows\Fonts\arial.ttf",
    )
    for candidate in candidates:
        try:
            return ImageFont.truetype(candidate, size=size)
        except OSError:
            pass
    return ImageFont.load_default()


# ----------------------------------------------------------------- chroma key
def magenta_background_mask(image: Image.Image) -> Image.Image:
    """Border-connected flat magenta key. Returns 255 where the sprite is."""
    rgb = image.convert("RGB")
    red, green, blue = rgb.split()
    magenta = ImageChops.multiply(
        ImageChops.multiply(
            ImageChops.subtract(red, green).point(lambda value: 255 if value >= 60 else 0),
            ImageChops.subtract(blue, green).point(lambda value: 255 if value >= 60 else 0),
        ),
        ImageChops.multiply(
            red.point(lambda value: 255 if value >= 110 else 0),
            blue.point(lambda value: 255 if value >= 110 else 0),
        ),
    )
    width, height = magenta.size
    work = magenta.copy()
    edge_seeds = []
    stride = max(1, min(width, height) // 512)
    for x in range(0, width, stride):
        edge_seeds.extend([(x, 0), (x, height - 1)])
    for y in range(0, height, stride):
        edge_seeds.extend([(0, y), (width - 1, y)])
    touched = 0
    # NOTE: read through work.getpixel(), not a cached load() accessor - ImageDraw.floodfill rewrites the
    # image core, which detaches an accessor taken before the call (the first seed then hides the rest).
    for point in edge_seeds:
        if work.getpixel(point) == 255:
            ImageDraw.floodfill(work, point, 128)
            touched += 1
    if touched == 0:
        raise ValueError("no magenta background reached the frame border")
    background = work.point(lambda value: 255 if value == 128 else 0)
    covered = background.histogram()[255] / (width * height)
    if not 0.05 <= covered <= 0.98:
        raise ValueError(f"magenta background coverage is implausible ({covered:.1%})")
    background = background.filter(ImageFilter.MaxFilter(3))
    return ImageChops.invert(background)


def largest_component_mask(mask: Image.Image) -> tuple[Image.Image, int]:
    """Keep the main subject plus any blob worth >= 0.3% of it; drop stray specks."""
    width, height = mask.size
    data = bytearray(mask.tobytes())
    visited = bytearray(len(data))
    components: list[list[int]] = []
    for start, value in enumerate(data):
        if not value or visited[start]:
            continue
        stack = [start]
        visited[start] = 1
        pixels: list[int] = []
        while stack:
            index = stack.pop()
            pixels.append(index)
            x = index % width
            for neighbour in (
                index - 1 if x > 0 else -1,
                index + 1 if x + 1 < width else -1,
                index - width,
                index + width,
            ):
                if 0 <= neighbour < len(data) and data[neighbour] and not visited[neighbour]:
                    visited[neighbour] = 1
                    stack.append(neighbour)
        components.append(pixels)
    if not components:
        raise ValueError("chroma key erased the whole sprite")
    components.sort(key=len, reverse=True)
    main = len(components[0])
    keep = bytearray(len(data))
    dropped = 0
    for pixels in components:
        if len(pixels) >= max(1, int(main * MIN_COMPONENT_RATIO)):
            for index in pixels:
                keep[index] = 255
        else:
            dropped += 1
    return Image.frombytes("L", (width, height), bytes(keep)), dropped


def snap_to_grid(image: Image.Image, mask: Image.Image) -> tuple[Image.Image, dict]:
    """Area-average onto the logical grid, preserving the masked mean colour."""
    bounds = mask.getbbox()
    if bounds is None:
        raise ValueError("sprite mask is empty")
    left, top, right, bottom = bounds
    width, height = right - left, bottom - top
    if width < 16 or height < 16:
        raise ValueError(f"sprite bounds are too small: {bounds}")
    long_side = max(width, height)
    cells_x = max(1, int(round(CONTENT_CELLS * width / long_side)))
    cells_y = max(1, int(round(CONTENT_CELLS * height / long_side)))

    rgb = image.convert("RGB").crop(bounds)
    subject = mask.crop(bounds)
    channels = []
    for channel in rgb.split():
        premultiplied = ImageChops.multiply(channel, subject)
        channels.append(premultiplied.resize((cells_x, cells_y), Image.Resampling.BOX))
    coverage = subject.resize((cells_x, cells_y), Image.Resampling.BOX)

    flat = bytearray(cells_x * cells_y * 3)
    opaque = bytearray(cells_x * cells_y)
    cov_pixels = coverage.load()
    channel_pixels = [channel.load() for channel in channels]
    for y in range(cells_y):
        for x in range(cells_x):
            cov = cov_pixels[x, y]
            index = y * cells_x + x
            if cov >= 128:
                opaque[index] = 255
                scale = 255.0 / cov
                for c in range(3):
                    value = int(round(min(255.0, channel_pixels[c][x, y] * scale)))
                    flat[index * 3 + c] = value
            else:
                pass   # transparent cell: RGB stays 0, alpha is 0
    grid = Image.frombytes("RGB", (cells_x, cells_y), bytes(flat))
    alpha = Image.frombytes("L", (cells_x, cells_y), bytes(opaque))
    return grid, {"size": (cells_x, cells_y), "alpha": alpha, "bounds": list(bounds),
                  "coverage": round(100 * (right - left) * (bottom - top) / (image.width * image.height), 2)}


def quantize_neutral(grid: Image.Image) -> Image.Image:
    """Luminance -> nearest step of the shared neutral ramp."""
    grey = grid.convert("L")
    lut = []
    for value in range(256):
        nearest = min(NEUTRAL_RAMP, key=lambda step: abs(step - value))
        lut.append(nearest)
    return Image.merge("RGB", (grey.point(lut),) * 3)


def quantize_color(grid: Image.Image, colors: int = MAX_COLORS_COLOR_ART) -> Image.Image:
    """Median-cut the sprite down to a small flat palette (Minecraft-like banding)."""
    reduced = grid.quantize(colors=colors, method=Image.Quantize.MEDIANCUT, dither=Image.Dither.NONE)
    return reduced.convert("RGB")


def build_sprite(raw_path: Path, neutral: bool) -> tuple[Image.Image, dict]:
    with Image.open(raw_path) as opened:
        source = opened.convert("RGB")
    if source.size != (RAW_SIZE, RAW_SIZE):
        raise ValueError(f"{raw_path.name}: expected {RAW_SIZE}x{RAW_SIZE}, got {source.size}")
    mask = magenta_background_mask(source)
    mask, dropped = largest_component_mask(mask)
    grid, info = snap_to_grid(source, mask)
    grid = quantize_neutral(grid) if neutral else quantize_color(grid)
    cell_sprite = Image.merge("RGBA", (*grid.split(), info["alpha"]))

    canvas = Image.new("RGBA", (GRID, GRID), (0, 0, 0, 0))
    cells_x, cells_y = cell_sprite.size
    canvas.paste(cell_sprite, ((GRID - cells_x) // 2, (GRID - cells_y) // 2))
    final = canvas.resize((FINAL_SIZE, FINAL_SIZE), Image.Resampling.NEAREST)

    alpha = final.getchannel("A")
    if alpha.getpixel((0, 0)) != 0 or max(alpha.getextrema()) != 255:
        raise ValueError(f"{raw_path.name}: final sprite must have a transparent exterior and opaque body")
    info["droppedComponents"] = dropped
    info["gridCells"] = [cells_x, cells_y]
    return final, info


# -------------------------------------------------------------------- reports
def build_overview(designs: dict, records_by_design: dict, output: Path) -> None:
    columns = 6
    tile_width, tile_height, margin, header = 176, 178, 28, 92
    rows = math.ceil(len(designs) / columns)
    width = columns * tile_width + 2 * margin
    height = header + rows * tile_height + margin
    sheet = Image.new("RGB", (width, height), (13, 19, 25))
    draw = ImageDraw.Draw(sheet)
    draw.text((margin, 20), "Minecraft · 43 design sprites (Qwen-Image-2.1)", font=font(28, True), fill=(236, 240, 241))
    draw.text((margin, 58), "36 independent designs in Minecraft material colours + 7 colourless family sprites for runtime tint",
              font=font(15), fill=(151, 165, 173))
    for index, (design_id, design) in enumerate(designs.items()):
        x = margin + (index % columns) * tile_width
        y = header + (index // columns) * tile_height
        draw.text((x + 8, y + 2), design_id, font=font(13, True), fill=(120, 210, 135))
        record = records_by_design[design_id]
        icon = Image.open(record["path"]).convert("RGBA")
        icon.thumbnail((112, 112), Image.Resampling.NEAREST)
        icon_x = x + (tile_width - icon.width) // 2
        icon_y = y + 22
        for checker_y in range(icon_y, icon_y + icon.height, 12):
            for checker_x in range(icon_x, icon_x + icon.width, 12):
                checker = (42, 48, 54) if ((checker_x - icon_x) // 12 + (checker_y - icon_y) // 12) % 2 == 0 else (63, 69, 75)
                draw.rectangle((checker_x, checker_y, min(checker_x + 11, icon_x + icon.width - 1),
                                min(checker_y + 11, icon_y + icon.height - 1)), fill=checker)
        sheet.paste(icon, (icon_x, icon_y), icon)
        draw.text((x + 8, y + 142), design["iconFile"][:26], font=font(11, True), fill=(227, 233, 236))
        draw.text((x + 8, y + 158), ("shared · tint" if design["neutral"] else "material colour")
                  + f" · {len(design['memberItemIds'])} item(s)", font=font(10), fill=(146, 161, 170))
    output.parent.mkdir(parents=True, exist_ok=True)
    sheet.save(output, format="PNG", optimize=True)


def build_html(project_root: Path, manifest: dict) -> None:
    report_dir = project_root / "reports" / "icon-themes"
    theme = "Minecraft"
    overview = f"{theme}-overview.png"
    designs = {design["designId"]: design for design in manifest["designs"]}
    items = manifest["themes"][theme]
    tiles = []
    for item in items:
        design_id = item["designId"]
        preview = item.get("familyPreviewFileName")
        if preview:
            path = html.escape(preview)
        else:
            path = f"../../Assets/icons/{theme}/{html.escape(item['fileName'])}"
        family = item.get("runtimeFamily")
        tint = item.get("runtimeTintHex")
        label = f"family {html.escape(family)} · #{tint}" if family else f"independent sprite · white tint"
        tiles.append(
            f'<article class="tile"><img loading="lazy" src="{path}" alt="{html.escape(item["publicName"])}" />'
            f'<div class="id">{item["itemId"]:03d} · {html.escape(item["dataBlockName"])}</div>'
            f'<div class="name">{html.escape(item["publicName"])}</div>'
            f'<code>{html.escape(item["fileName"])}</code><div class="family">{label}</div></article>'
        )
    family_rows = []
    for record in manifest["sharedFamilies"][theme]:
        family_rows.append(
            f'<li><code>{html.escape(record["fileName"])}</code> · {html.escape(record["family"])} · '
            f'{len(record["memberItemIds"])} items · <span class="meta">#{record["sha256"][:12]}</span></li>'
        )
    document = f'''<!doctype html>
<html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>ItemMarkerProMax · Minecraft icon review</title>
<style>
:root{{color-scheme:dark;--bg:#0c1217;--line:#293740;--ink:#e8edf0;--muted:#91a1aa}}
*{{box-sizing:border-box}}body{{margin:0;background:var(--bg);color:var(--ink);font:14px/1.5 Segoe UI,Arial,sans-serif}}
main{{max-width:1480px;margin:auto;padding:32px 24px 60px}}.hero{{padding:22px 26px;border-bottom:1px solid var(--line)}}
h1{{margin:0 0 7px;font-size:30px;letter-spacing:.02em}}.meta{{color:var(--muted)}}.links{{display:flex;gap:18px;margin-top:12px}}a{{color:#a8d8a7}}
section{{margin:30px 0}}section header{{display:flex;justify-content:space-between;align-items:center;gap:18px;margin-bottom:14px}}h2{{margin:0;font-size:23px}}section p{{margin:3px 0;color:var(--muted)}}
.grid{{display:grid;grid-template-columns:repeat(auto-fill,minmax(150px,1fr));gap:18px}}.tile{{min-width:0;padding:4px;text-align:center}}.tile img{{display:block;width:112px;height:112px;object-fit:contain;margin:0 auto 8px;background-color:#263038;background-image:linear-gradient(45deg,#3b454e 25%,transparent 25%,transparent 75%,#3b454e 75%),linear-gradient(45deg,#3b454e 25%,transparent 25%,transparent 75%,#3b454e 75%);background-position:0 0,8px 8px;background-size:16px 16px;image-rendering:pixelated}}.id{{overflow:hidden;color:var(--muted);font:11px/1.4 Consolas,monospace;text-overflow:ellipsis;white-space:nowrap}}.name{{min-height:22px;font-weight:650}}code{{display:block;overflow:hidden;color:#87959d;font-size:10px;text-overflow:ellipsis;white-space:nowrap}}.family{{margin-top:4px;color:#b7c5cc;font:10px Consolas,monospace}}
ul.families{{list-style:none;padding:0;display:grid;grid-template-columns:repeat(auto-fill,minmax(320px,1fr));gap:6px}}
@media(max-width:600px){{main{{padding:16px 12px}}h1{{font-size:24px}}section header{{align-items:flex-start;flex-direction:column}}.grid{{grid-template-columns:repeat(2,minmax(0,1fr))}}}}
</style><body><main><div class="hero"><h1>Minecraft item sprites · 1.1.1</h1>
<div class="meta">43 designs ({len(designs)}) · 66 item mappings · 7 shared tint families · colourless family sprites, material-coloured independent sprites · transparent PNGs, no plates or frames</div>
<div class="links"><a href="{overview}" target="_blank">Open full design sheet</a><a href="family-color-preview-Minecraft.png" target="_blank">Open runtime tint preview</a><a href="icon-map.csv">Open item mapping CSV</a></div></div>
<section><header><div><h2>Shared families</h2><p>One colourless sprite per family; the marker multiplies it by each item's unchanged Color.</p></div></header><ul class="families">{"".join(family_rows)}</ul></section>
<section id="Minecraft"><header><div><h2>All 66 item mappings</h2><p>Every definition resolves to one of the 43 sprites above.</p></div></header><div class="grid">{"".join(tiles)}</div></section></main></body></html>'''
    (report_dir / "index.html").write_text(document, encoding="utf-8")


# ----------------------------------------------------------------------- main
def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--project-root", type=Path, default=Path(__file__).resolve().parents[1])
    parser.add_argument("--raw-root", type=Path,
                        default=Path(__import__("os").environ.get("PI_SCRATCH_DIR", "")) / "itemmarker-icon-generation" / "v114",
                        help="folder holding <designId>.png plus evidence/<designId>.json")
    args = parser.parse_args()
    root = args.project_root.resolve()
    raw_root = args.raw_root.resolve()
    settings_path = root / "Settings" / "ItemInLevelMarkerDefinitions.json"
    definitions = json.loads(settings_path.read_text(encoding="utf-8-sig"))
    if len(definitions) != 66:
        raise SystemExit(f"Expected 66 definitions, found {len(definitions)}")
    designs = load_designs()
    spec = load_design_spec()

    # Preflight every input before touching committed assets.
    evidence: dict[str, dict] = {}
    for design_id, design in designs.items():
        raw = raw_root / f"{design_id}.png"
        ev = raw_root / "evidence" / f"{design_id}.json"
        if not raw.is_file() or not ev.is_file():
            raise FileNotFoundError(f"missing generation input for {design_id}: {raw} / {ev}")
        record = json.loads(ev.read_text(encoding="utf-8"))
        required = ("seed", "rawSha256", "model", "selectedAttempt", "selectedVisualVerdict", "gatePass", "postSha256", "gridSha256", "promptProvenance")
        for field in required:
            if field not in record or record[field] in ("", None):
                raise ValueError(f"generation evidence for {design_id} lacks {field}")
        if record["promptProvenance"] == "retained":
            if not record.get("promptId") or not record.get("prompt"):
                raise ValueError(f"retained prompt evidence is incomplete for {design_id}")
        elif record["promptProvenance"] == "not-retained":
            if record.get("promptId") is not None or record.get("prompt") is not None:
                raise ValueError(f"unretained prompt fields must stay null for {design_id}")
        else:
            raise ValueError(f"unknown prompt provenance for {design_id}: {record['promptProvenance']}")
        if record["rawSha256"] != sha256(raw):
            raise ValueError(f"generation evidence hash does not match the PNG: {design_id}")
        if record["gatePass"] is not True:
            raise ValueError(f"selected attempt did not pass the pixel gate: {design_id}")
        evidence[design_id] = record

    apply_family_configuration(definitions)
    theme = "Minecraft"
    theme_dir = root / "Assets" / "icons" / theme
    theme_dir.mkdir(parents=True, exist_ok=True)
    records: list[dict] = []
    for design_id, design in designs.items():
        destination = theme_dir / design["iconFile"]
        final, info = build_sprite(raw_root / f"{design_id}.png", bool(design["neutral"]))
        final.save(destination, format="PNG", optimize=True)
        record = {
            "designId": design_id,
            "fileName": design["iconFile"],
            "path": destination,
            "neutral": bool(design["neutral"]),
            "minecraftAnchor": design["anchor"],
            "memberItemIds": list(design["memberItemIds"]),
            "sha256": sha256(destination),
            "sourceSize": [RAW_SIZE, RAW_SIZE],
            "gridCells": info["gridCells"],
            "contentPercent": info["coverage"],
            "droppedComponents": info["droppedComponents"],
            "selectedAttempt": int(evidence[design_id]["selectedAttempt"]),
            "selectedVisualVerdict": evidence[design_id]["selectedVisualVerdict"],
            "gatePass": bool(evidence[design_id]["gatePass"]),
            "postSha256": evidence[design_id]["postSha256"],
            "gridSha256": evidence[design_id]["gridSha256"],
            "promptProvenance": evidence[design_id]["promptProvenance"],
            "promptId": evidence[design_id].get("promptId"),
            "seed": int(evidence[design_id]["seed"]),
            "rawSha256": evidence[design_id]["rawSha256"],
            "rawPath": str(raw_root / f"{design_id}.png"),
            "prompt": evidence[design_id].get("prompt"),
            "model": evidence[design_id]["model"],
            "status": evidence[design_id].get("status", "success"),
        }
        records.append(record)

    shared_families = build_shared_family_assets(root, definitions, {theme: records})
    settings_path.write_text(json.dumps(definitions, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    audit = audit_minecraft_assets(root)

    reports = root / "reports" / "icon-themes"
    reports.mkdir(parents=True, exist_ok=True)
    records.sort(key=lambda row: row["designId"])
    by_design = {record["designId"]: record for record in records}
    build_overview(designs, by_design, reports / f"{theme}-overview.png")

    design_manifest = []
    for record in records:
        design_manifest.append({
            "designId": record["designId"],
            "iconFile": record["fileName"],
            "anchor": record["minecraftAnchor"],
            "neutral": record["neutral"],
            "memberItemIds": record["memberItemIds"],
            "selectedAttempt": record["selectedAttempt"],
            "selectedVisualVerdict": record["selectedVisualVerdict"],
            "gatePass": record["gatePass"],
            "postSha256": record["postSha256"],
            "gridSha256": record["gridSha256"],
            "promptProvenance": record["promptProvenance"],
            "seed": record["seed"],
            "promptId": record["promptId"],
            "rawSha256": record["rawSha256"],
            "sha256": record["sha256"],
            "gridCells": record["gridCells"],
            "prompt": record["prompt"],
        })

    item_records = []
    for key, definition in sorted(definitions.items(), key=lambda pair: int(pair[0])):
        item_id = int(definition.get("ItemID", key))
        design_id = design_for_item(item_id)
        record = by_design[design_id]
        family_name = family_for_item(item_id)
        item_records.append({
            "itemId": item_id,
            "dataBlockName": definition["DataBlockName"],
            "publicName": definition.get("PublicName", definition["DataBlockName"]),
            "designId": design_id,
            "fileName": record["fileName"],
            "runtimeIconFileName": definition["CustomIconFileName"],
            "runtimeFamily": family_name,
            "runtimeTintHex": TINT_HEX[item_id] if family_name else WHITE_TINT,
            "familyPreviewFileName": (f"family-previews/{theme}/{item_id:03d}.png" if family_name else None),
            "sha256": record["sha256"],
        })

    manifest = {
        "model": "Qwen-Image-2.1",
        "provider": "local ComfyUI 0.37.0 native API (127.0.0.1:8188); unet qwen-image-2.1-Q5_K_M.gguf, "
                    "text encoder qwen3vl_8b_w4a8.safetensors via TextEncodeQwenImage21, vae qwen_image_2.1_vae_bf16.safetensors",
        "generatedAtUtc": datetime.now(timezone.utc).isoformat(),
        "sourceResolution": [RAW_SIZE, RAW_SIZE],
        "outputResolution": [FINAL_SIZE, FINAL_SIZE],
        "logicalGrid": f"{GRID}x{GRID} logical pixels, {CELL}px per pixel, content capped at {CONTENT_CELLS} cells",
        "sampling": {"steps": spec["model"]["steps"], "cfg": spec["model"]["cfg"],
                     "sampler": spec["model"]["sampler"], "scheduler": spec["model"]["scheduler"]},
        "visualReference": "Minecraft Java Edition inventory sprite language (blocky prisms, stepped tones, one functional detail); "
                           "generated locally, no external icon art copied",
        "alpha": "binary alpha (0/255 only) after chroma-key removal; no plate, frame, shadow, halo or floating specks",
        "palette": {
            "sharedFamilies": f"colourless neutral ramp {NEUTRAL_RAMP} so runtime tint cannot dirty the art",
            "independentDesigns": f"median-cut palette, at most {MAX_COLORS_COLOR_ART} colours per sprite, "
                                  "natural Minecraft material colours, runtime Color is #FFFFFF",
        },
        "runtimeColorRule": "Shared family sprites are colourless and ItemMarkerBase.SetColor multiplies them by each item's "
                            "unchanged historic Color; independent sprites are already full colour and run with Color #FFFFFF.",
        "designs": design_manifest,
        "themes": {theme: item_records},
        "sharedFamilies": shared_families,
        "styleAudit": {
            "reviewedSpriteCount": len(audit),
            "gridAligned": True,
            "binaryAlpha": True,
            "maxColoursIndependent": MAX_COLORS_COLOR_ART,
            "neutralRamp": list(NEUTRAL_RAMP),
        },
    }
    (reports / "icon-manifest.json").write_text(json.dumps(manifest, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    (reports / "qwen-generation-evidence.json").write_text(json.dumps({
        "model": spec["model"],
        "promptTemplate": spec["promptTemplate"],
        "neutralMaterial": spec["neutralMaterial"],
        "designs": [{"designId": design_id, **{k: evidence[design_id].get(k) for k in
                                                ("selectedAttempt", "selectedVisualVerdict", "gatePass", "postSha256", "gridSha256", "seed", "promptId", "rawSha256", "prompt", "model", "status", "promptProvenance")}}
                    for design_id in designs],
    }, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    (reports / "minecraft-icon-audit.json").write_text(json.dumps({
        "theme": theme,
        "reviewedPngCount": len(audit),
        "designs": len(designs),
        "criteria": [
            f"{FINAL_SIZE}x{FINAL_SIZE} RGBA",
            f"{CELL}px logical pixel grid ({GRID}x{GRID}), content inside {CONTENT_CELLS} cells",
            "binary alpha with transparent corners",
            f"shared family sprites colourless on ramp {list(NEUTRAL_RAMP)}",
            f"independent sprites at most {MAX_COLORS_COLOR_ART} colours",
        ],
        "icons": audit,
    }, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")

    missing_prompt_records = sum(1 for row in evidence.values() if row["promptProvenance"] != "retained")
    generation_record = (
        "# Minecraft icon generation record (1.1.1)\n\n"
        f"- Model: `Qwen-Image-2.1` (GGUF Q5_K_M) through local ComfyUI 0.37.0 native API; "
        f"{spec['model']['steps']} steps, cfg {spec['model']['cfg']}, {spec['model']['sampler']}/{spec['model']['scheduler']}.\n"
        f"- Catalogue: {len(designs)} design sprites (7 shared tint families + 36 independent designs) serving 66 item definitions, "
        f"all {FINAL_SIZE}×{FINAL_SIZE} RGBA.\n"
        f"- Grid: {GRID}×{GRID} logical pixels at {CELL}px, hard edges, nearest-neighbour upscale.\n"
        f"- Exact attempt prompts and prompt IDs are retained for {len(designs) - missing_prompt_records}/43 selected designs. "
        f"The other {missing_prompt_records} are marked `not-retained`; no prompt text or ID was reconstructed.\n"
        "- Selected attempt numbers, raw/grid/post SHA-256 values, gate results and visual verdicts are recorded in `qwen-generation-evidence.json` "
        "and `FINAL-43-ICON-RECONCILIATION-20261029.json`.\n"
        "- Shared family sprites stay colourless so the existing per-item `Color` multiplies cleanly; independent designs use "
        "Minecraft material colours and run with `Color #FFFFFF`.\n"
        "- Style checks: 32×32 logical grid, binary alpha, transparent margin and the unchanged A1–A5 pixel gates.\n"
        "- Reports: `icon-map.csv` (66 rows), `icon-manifest.json`, `minecraft-icon-audit.json`, "
        "`Minecraft-overview.png`, `family-color-preview-Minecraft.png`, `index.html`.\n"
    )
    (reports / "generation-record.md").write_text(generation_record, encoding="utf-8")

    with (reports / "icon-map.csv").open("w", newline="", encoding="utf-8-sig") as stream:
        writer = csv.writer(stream)
        writer.writerow(["ItemID", "DataBlockName", "PublicName", "DesignId", "RuntimeIconFileName", "Family", "TintHex",
                         "Design_SHA256"])
        for item in item_records:
            writer.writerow([item["itemId"], item["dataBlockName"], item["publicName"], item["designId"],
                             item["runtimeIconFileName"], item["runtimeFamily"] or "", item["runtimeTintHex"], item["sha256"]])

    build_html(root, manifest)

    if len(designs) != 43:
        raise ValueError(f"expected 43 designs, found {len(designs)}")
    if len({record["sha256"] for record in records}) != len(records):
        raise ValueError("duplicate sprite hashes in the design set")
    family_members = {item_id for family in FAMILIES.values() for item_id in family["itemIds"]}
    white_items = [item for item in item_records if item["runtimeFamily"] is None]
    if any(item["runtimeTintHex"] != WHITE_TINT for item in white_items):
        raise ValueError("independent designs must run with a white tint")
    if len(white_items) != 36 or len(family_members) != 30:
        raise ValueError(f"expected 36 independent + 30 family items, found {len(white_items)} / {len(family_members)}")

    print(f"THEME={theme};DESIGNS={len(records)};PNG_FILES={len(records)};SHARED_FAMILIES={len(shared_families[theme])}")
    print(f"MODEL=Qwen-Image-2.1;BACKEND=ComfyUI-native-api;MAPPINGS={len(item_records)};SHARED_ITEMS={len(family_members)};"
          f"WHITE_TINT_ITEMS={len(white_items)};ALPHA=RGBA-binary;SIZE={FINAL_SIZE}x{FINAL_SIZE};GRID={GRID}")
    print(f"OVERVIEW={reports / (theme + '-overview.png')}")
    print(f"MANIFEST={reports / 'icon-manifest.json'}")
    print(f"PREVIEW={reports / 'index.html'}")
    print(f"FAMILY_PREVIEW={reports / 'family-color-preview-Minecraft.png'}")
    return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except Exception as exc:
        print(f"FINALIZE_FAILED: {exc}", file=sys.stderr)
        raise
