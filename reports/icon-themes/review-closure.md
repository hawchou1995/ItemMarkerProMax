# 1.1.4 图标审片闭环收据（本地，未安装/未发布/未实机）

本文件是独立视觉复核（`independent-visual-review/REPORT-independent-visual-review.md`）与独立代码复核
（`code-review/independent-code-review-1.1.4.md`）的 V/C 逐项收据。数字全部由本轮实测得出；未做的事明确写成未做。

## 1. 视觉项 V1–V4（重绘收据）

| 项 | 缺陷（独立复核结论） | 处理 | 新 seed | 结果 |
|---|---|---|---|---|
| V1 microdrive / `183_Pickup_Microdrive.png` | 主体上方悬浮 31 格独立块、无中央盘，64px 下两轮认读不一致 | Qwen 重绘：单一连续轮廓 + 三枚触点 + 中央方形盘窗，显式禁止悬浮件 | 2026103001 | **PASS**（s1=4 s2=5 s4=5 decor=no），连通域 1 / 内部孔 0 |
| V2 glp2 / `169_Pickup_GLP-2.png` | 瓶盖与瓶身隔 1 整行（raw 中仅 40–127% 覆盖薄连，被 128 阈值切断） | 重绘：肩部 ≥2 格厚 | 2026103011 | **PASS**（s1=4 s2=5 s4=5），连通域 1 / 孔 0 |
| V3 tripmineglue / `144_CONSUMABLE_Tripmine_Glue.png` | 2×2 悬浮块；首版重绘后卡扣/扳机丢失被真实审片判 FAIL（s2=3 s4=3） | 二次重绘：L 型卡扣 + 扳机刻进同一轮廓、琥珀色 | 2026103021 | **PASS**（s1=4 s2=5 s4=5），连通域 1 / 孔 0 |
| V4 plant / `153_Pickup_Plant_sample.png` | 1 个孤立格 + 2 个多余内部孔 | 重绘：叶片/茎/根两格实接、禁止散点 | 2026103013 | **PASS**（s1=4 s2=5 s4=5），连通域 1 / 孔 0 |

- 判定路线依据：raw 掩膜 vs 32 格覆盖图对比显示，四处断裂处 raw 只给了 40–127% 的单格连接（低于 128 契约），
  因此按"raw 不佳 → Qwen 重绘"，**没有改栅格化阈值、没有手绘补块**。
- 全局"桥接填补"方案实测会改动 15 张图，违反"其余图 hash 原样"，已弃用（模拟脚本留在会话 scratch）。
- 全量复审：`REVIEWED=41; PASS=41; FAIL=0`（仅对 4 张重绘图真实调用 qwen3-vl-plus）。

## 2. 共享家族 tint（9 家族）

- 结果：**9/9 PASS**（先 8/9，HSU 返修后升至 9/9）。
- HSU 返修（唯一缺口，只动这一族）：该族 7 个成员原本就是两种颜色 —— 137/141/143/170 = `#27AA7A`、
  145/175/177 = `#993710`，因此只有「绿组 vs 棕组」一条合法可分轴，**同色成员没有被拆开**。
  实测染色后（真实 `post/Shared_HSU.png` 乘法）两组 CIEDE2000 = 68.0、棕色 L*=24，偏暗；
  候选 A（`#2FD79C`/`#B84A14`）把它抬到 78.2、棕色 L*=31；候选 B（`#35E0B0`/`#8A2C0A`）虽色差 78.5
  但把棕色压到 L*=21，被可见性护栏否决。写入 A 后真实复审同一张 sheet：**5 分 / 7 条全相符 / 5 分 / 无**，
  可分性 2→5，家族由 FAIL 转 PASS。颜色只写在 `SharedItemIconFamilies.TINT_HEX` 与 `Settings` 两处并同步预览。
- 答案留档：`review/tints/hsu-ask-1.raw.md`（严格四节模板的原始答复）；此前 v2/v3 答复保留在
  `review/tints/verdicts.json` 的 `previousAnswers` 字段，未覆盖。
- 其余 8 家族由 v3 解析器**原样重解析**既有答复得出（0 次追加模型调用），逐条 `answered == members`、`mism == 0`。

## 3. 代码/门禁项 C1–C7（修复收据）

| 项 | 缺陷 | 修复位置 | 验证 |
|---|---|---|---|
| C1 | 第 4 项只读首行含"无"即放行（fail-open） | `gen/review-tints.py` `score()`：整节归一化后必须整行等于「无」且不得出现成员 ID | 回归反例 `无。(089 略暗)`、`无。147 太暗` 均 FAIL |
| C2 | 无颜色词成员免检 | 期望色改由 `Settings/ItemInLevelMarkerDefinitions.json` 逐成员给出，rubric 要求逐条比对；同色组标注"必须长得一样" | hsu/cargocrate 等无颜色词家族现在逐条作答（7/7、2/2） |
| C3 | 缺答/无法解析=0 不符即放行 | `score()` 增加 `missingAnswers`/`unparsableAnswers`，任一非空即 FAIL | 反例"缺 180 行"、"180 = 深紫偏蓝" 均 FAIL |
| C4 | 色值双份真相（脚本硬编码 TINTS） | 删除硬编码，运行时读 Settings 并与 `SharedItemIconFamilies.TINT_HEX` 断言 **34/34** | 每次运行首行打印 `tint source of truth: 34/34`，不一致即非零退出 |
| C5 | root 9 图只数数量 | `scripts/Verify.ps1` 新增 `tests/legacy-root-icons.json` 逐字节哈希门（集合 + SHA-256） | Verify 输出 `LEGACY_ROOT=9`，篡改任一字节即抛错 |
| C6 | `assertTrue(... or True)` 空断言 | `tests/test_minecraft_icon_style.py` 改为 iconFile/seed>0/subject 三个真实断言 | `Ran 5 tests OK` |
| C7 | 930/22-22 被读成 1.1.3 实机结论 | `COMPATIBILITY-REPORT.md` 新增 1.1.4 节并声明为本地离线门禁；README 同步 | 与 Verify 输出逐字对齐 |

- 解析器回归：`PARSER_TESTS=PASS;CASES=8;FAILED=0`（3 个 fail-open 反例 + 1 个无法解析反例 + 1 个不符反例
  + 1 个正例 + 真实色映射 34/34 + 旧答复重解析对照）。

## 4. 未做的事（不得声称）

- 未安装到 Survival、未发布 Thunderstore、未启动游戏：**关卡内标记/图标/乘法染色均未实机验证**。
- 未改任何已通过图；除 V1–V4 外 37 张成品与上一候选包字节相同。
- 未把任何 FAIL 改成 PASS，未放宽门禁阈值。

## 5. 与独立复核的对应

- 视觉复核 §4「致命/次要」四条 → 全部重绘并复测（§1）。
- 代码复核 D1/D2/D3/D4/D5/D7/D8 → C1/C2/C3/C4/C5/C6/C7 全部修复；D6（Build-Package allow-list 偏宽）与
  D9（版本号硬编码，fail-closed）按"可接受/信息"保留，未改。

## 6. HSU 配色变更记录（唯一改动颜色的家族）

| 项 | before | after | 依据 |
|---|---|---|---|
| NEONATE HSU（137/141/143/170） | `#27AA7A` (39,170,122) | `#2FD79C` (47,215,156) | 提亮/提饱和，保持"青绿=新生儿"语义 |
| IMPRINTED HSU（145/175/177） | `#993710` (153,55,16) | `#B84A14` (184,74,20) | 提亮到 L*31，保持"锈棕=已烙印"语义 |
| 染色后两组 CIEDE2000 | 68.0 | 78.2 | 由真实精灵图乘法实测 |
| 真实复审可分性 | 2 | 5 | qwen3-vl-plus 对同一张 sheet |

未改动：keycards 11 色、glowstick/ammopack/cargocrate/harddrive/datasphere/mwp/memstick 全部色值、41 张成品图、门禁阈值。
