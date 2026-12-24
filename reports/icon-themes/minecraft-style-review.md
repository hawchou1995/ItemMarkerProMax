# Minecraft icon visual audit

- Review date (UTC): `2026-10-24`.
- Scope: all 66 resource sprites and 2 shared silhouettes (68 PNGs).
- Style target: Minecraft voxel/pixel art, transparent exterior, no decorative borders, plates, tiles, or shadows.
- Result: PASS; 8 files cleaned across two passes; final residual pass removed purple pixels from 3 files; 0 large edge-connected backing artifacts remain.
- Cleanup rule: edge-connected near-white plates plus reviewed magenta/purple predicates; retain the yellow-keycard chip and memory-stick item colors.
- Automated checks: 256×256 RGBA, transparent corners, Minecraft-only manifest, zero residual boundary mask, zero purple-shadow count for the three whitelisted designs, and idempotent second pass.
- Visual evidence: `Minecraft-overview.png`, `family-color-preview-Minecraft.png`, and `minecraft-cleanup-review-final2.png`; previews only, not in-game captures.
- Per-file sizes, residual ratios, and SHA-256 values: `minecraft-icon-audit.json`.
