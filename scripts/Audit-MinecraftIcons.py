#!/usr/bin/env python3
"""Audit the Minecraft sprite set for the selected 1.1.1 pixel-art contract.

Checks (all hard failures, no warnings):
  * exactly the 43 design sprites declared in ``scripts/icon-designs.json``,
  * 256x256 RGBA with binary alpha and transparent corners,
  * every 8px block uniform -> the sprite is real pixel art on a 32x32 logical grid,
  * content stays inside the 28-cell drawing area (no full-bleed plate/frame band),
  * shared family sprites are colourless and live on the neutral ramp,
  * independent sprites stay at or below 14 colours.

Prints one line per sprite and a summary; exits non-zero on the first violation.
"""
from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

from SharedItemIconFamilies import audit_minecraft_assets, design_for_item, family_for_item, load_designs


def main() -> int:
    parser = argparse.ArgumentParser(description="Audit the Minecraft sprite set.")
    parser.add_argument("--project-root", type=Path, default=Path(__file__).resolve().parents[1])
    parser.add_argument("--json", action="store_true", help="also print the machine-readable report")
    args = parser.parse_args()
    root = args.project_root.resolve()

    try:
        report = audit_minecraft_assets(root)
    except Exception as exc:  # noqa: BLE001 - the gate must fail loudly
        print(f"ICON_AUDIT_FAILED: {exc}", file=sys.stderr)
        return 1

    designs = load_designs()
    for row in report:
        design = designs[row["designId"]]
        role = "shared-neutral" if design["neutral"] else "material-colour"
        print(f"{row['file']:<46} {row['designId']:<16} {role:<15} blocks={row['blocks']:<3} "
              f"colours={row['colors']:<3} opaque={row['opaquePercent']:>6.2f}%")
    members = sum(len(design["memberItemIds"]) for design in designs.values())
    print(f"SPRITES={len(report)};DESIGNS={len(designs)};ITEM_MAPPINGS={members};"
          f"SHARED_FAMILIES={sum(1 for d in designs.values() if d['neutral'])};STATUS=PASS")
    if args.json:
        print(json.dumps(report, ensure_ascii=False, indent=2))
    _ = (design_for_item, family_for_item)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
