# Minecraft icon generation record (1.1.1)

- Model: `Qwen-Image-2.1` (GGUF Q5_K_M) through local ComfyUI 0.37.0 native API; 25 steps, cfg 1, euler/simple.
- Catalogue: 43 design sprites (7 shared tint families + 36 independent designs) serving 66 item definitions, all 256×256 RGBA.
- Grid: 32×32 logical pixels at 8px, hard edges, nearest-neighbour upscale.
- Exact attempt prompts and prompt IDs are retained for 39/43 selected designs. The other 4 are marked `not-retained`; no prompt text or ID was reconstructed.
- Selected attempt numbers, raw/grid/post SHA-256 values, gate results and visual verdicts are recorded in `qwen-generation-evidence.json` and `FINAL-43-ICON-RECONCILIATION-20261029.json`.
- Shared family sprites stay colourless so the existing per-item `Color` multiplies cleanly; independent designs use Minecraft material colours and run with `Color #FFFFFF`.
- Style checks: 32×32 logical grid, binary alpha, transparent margin and the unchanged A1–A5 pixel gates.
- Reports: `icon-map.csv` (66 rows), `icon-manifest.json`, `minecraft-icon-audit.json`, `Minecraft-overview.png`, `family-color-preview-Minecraft.png`, `index.html`.
