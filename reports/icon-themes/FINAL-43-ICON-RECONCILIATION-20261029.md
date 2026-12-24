# Minecraft icons — final 43-item reconciliation (2026-10-29)

## Result

- Selected: **43/43 accepted** under the established rule: **PASS 14 / READABLE 29 / FAIL 0**.
- Strict double-pass: **14/43**.
- Official Assets, project build/package, and Thunderstore release were not modified.
- Original gate thresholds and 6000 MiB generation floor were not changed; no other inference services were stopped.

## Retries of the nine remaining R29 failures

| Design | Final selected | Final visual | Key evidence |
|---|---:|---|---|
| `ammopacktool` | a9 | **READABLE** | R31 a9 gate PASS (luma=8), visually READABLE; blind read focuses on wrench and measured silhouette is square. |
| `barrier` | a10 | **READABLE** | R30 a10 gate PASS; 32px features support READABLE. |
| `cargocrate` | a8 | **READABLE** | R30 a8 gate PASS; 32px features support READABLE. |
| `glowstick` | a4 | **READABLE** | R30 a4 gate PASS; 32px features support READABLE. |
| `highsecopen` | a6 | **READABLE** | R30 a6 gate PASS; 32px features support READABLE. |
| `hsu` | a3 | **READABLE** | R30 a3 gate PASS; 32px features support READABLE. |
| `memstick` | a9 | **PASS** | R34 a9 gate PASS; A1 bboxFill=0.9253, holeRatio=0.0747; A5 interior-boundary mean difference=68.6; CPU VLM reads USB drive and all four features are present. |
| `portalkey` | a4 | **PASS** | R30 a4 strict PASS; blind keyword key and all target features visible. |
| `shapedmine` | a5 | **READABLE** | R30 a5 gate PASS; 32px features support READABLE. |

## Detailed attempt disposition

| Design / attempt | Gate | Manual visual | failedGates | raw SHA-256 |
|---|---|---|---|---|
| `ammopacktool a8` | FAIL | NOT_ELIGIBLE_GATE_FAIL | A3_luma_levels | `c12d178a42c77ca1ca8dd56ebf8e24a51143d735894b824ba118e60898339377` |
| `barrier a10` | PASS | READABLE | — | `a3ebe6203643c39ac043f77624c0a6ad5a95ccc87959ba0a307094042011e7a3` |
| `cargocrate a8` | PASS | READABLE | — | `64ecbd8365bc884d93e1bacd979221ff68070407d63a256e09fe6c849ac08af1` |
| `glowstick a4` | PASS | READABLE | — | `5c4928b55db5314f159ddd7564447475e905472c10ba30c2429c2c2a3c7b90ed` |
| `highsecopen a6` | PASS | READABLE | — | `626610c1463fc8dff9d9ba5e49df45072cfa7ea441f562899851066ae9c81d9c` |
| `hsu a3` | PASS | READABLE | — | `7fe784c08b67a4e96fc6ae7c28210571cb61c49852fce2a6b530f29aefe16fd0` |
| `memstick a5` | FAIL | NOT_ELIGIBLE_GATE_FAIL | A1_bboxFill_lt_0.97 | `e76b3660a2cd82adf84f60c1a935a59436a3107fa7ba877baeca22f5dbc0a71e` |
| `portalkey a4` | PASS | PASS | — | `e03d3d18a766e5a929dc5c88fc7bd7a6cd5841079abe5537207913776ee3b742` |
| `shapedmine a5` | PASS | READABLE | — | `4ef3be758a04b259f22f6ef1e8085e6f79672f80da0f38526ffa53129defac21` |
| `ammopacktool a9` | PASS | READABLE | — | `557ebfc93424751f34fee9be6a8fe45dc0e1cb4ac81e6d0b6d7adfa5ac449080` |
| `memstick a9` | PASS | PASS | — | `57d294166c79703716e5c5440399c683cf9c6b17b09e09e7a40d4aa19df07db4` |
| `memstick a6` | FAIL | NOT_ELIGIBLE_GATE_FAIL | A5_outline | `9b27614968b340d25975b738935e0d807bce97c999418a25717c516d990d9d9e` |
| `memstick a7` | FAIL | NOT_ELIGIBLE_GATE_FAIL | A5_outline | `ffa84ff8898e12eade832cdd96fd9dbf98bc457a47e52c256bbfa28a40bb1a6c` |
| `memstick a8` | FAIL | NOT_ELIGIBLE_GATE_FAIL | A5_outline | `91953e5a6eafd2781973f7922efd0f962ae7764277a674c33a90595dd1c90d1d` |

## VLM alias correction and review provenance

The local reviewer returned automatic FAIL for gate-pass R30/R31/R34 candidates because its fixed blind-alias map lacks several new design IDs. Raw two-round replies and receipts remain unchanged. Manual adjudication uses the design's expected keywords plus the actual 32px grid. The direct synonym `USB drive` is accepted for `memstick` only because targeted checks identify the USB connector, through-hole, body, and band, and the image matches the portrait intent.

- R30 gate-pass visual receipts: `review-generated-visuals-r30-20261029/` (7/7 raw/meta/gate and grid SHA bindings).
- R31 `ammopacktool a9` CPU receipt: `review-generated-visuals-r31-20261029/receipt_followup_v4c_ammopacktool_a9.json`.
- R34 `memstick a9` CPU receipt: `review-generated-visuals-r34-20261029/receipt_followup_v4c_memstick_a9.json`; `num_gpu=0`, Ollama VRAM=0.

## Verification

- Final selected rows: 43 unique designs; each selected attempt is the highest gate-pass attempt and its raw SHA matches the gate ledger.
- All R30–R34 retry raw/meta/gate hashes were validated before disposition.
- ComfyUI generation batches: R30 9/9, R31 2/2, R32 1/1, R33 1/1, R34 1/1; gate history is preserved, including failed attempts.
- ComfyUI queue at completion: 0/0.
