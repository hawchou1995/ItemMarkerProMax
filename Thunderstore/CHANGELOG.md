# 更新日志

## 1.5.6 — 2026-12-31

- **共享准备**：没有兼容接收端时，跳过共享准备中的条目过滤、分块缓冲与线格式序列化（仍先按现有能力协议确认会话、发布自身能力并刷新成员名单，不把未知当作无接收端）；此时不编码、不发送，也不递增共享序号，因此无接收端时不再报告“截断”。有兼容接收端时仍按原协议编码并逐端发送，发送内容、序号递增、重试退避与接收端结果保持不变；本地标记的显示、选择与去重不受影响。
- **首次 NB 扫描**：选中目标复用收集阶段已读出的区 ID、区显示编号、维度与节点 ID，减少重复读取；放置已排除的实例跳过显示名与键读取；物品的公共名/原型名只在带词筛选或终端键为空时读取；设施位置身份只读取一次。目标选择、身份、去重与日志字段保持不变。
- 启动日志构建标识为 `[DIAG] build: 1.5.6 scan/share prep trim + paced NB visibility + stack-safe custom-data hooks + marker-side bottom anchor + placement diagnostics`；`scripts/Verify-NativeIndexLogs.py` 默认验收目标同步为 1.5.6，保留 1.5.4-rc2 legacy 契约。
- 依赖仍为 `BepInEx-BepInExPack_GTFO-3.2.4` 与 `HawChow-HawCore-1.3.28`，文档链接与图标不变。
- 反馈渠道：[qingju.me](https://qingju.me) ｜ 开黑语音频道：[小黑盒语音](https://chat.xiaoheihe.cn/in1wpsjd)。

## 1.5.5 — 2026-12-30

- **1.5.5（尚未双端实机验证，无性能改善数字结论）**：1.5.4 已在插件启动加载时读取图标，并在进关电梯后段按原生列表分帧补索引；1.5.5 进一步把 NB 新增标记的显示分摊到多帧，并增加有界计时。尚未实机验证，不承诺实际改善。启动日志构建标识为 `[DIAG] build: 1.5.5 paced NB visibility + stack-safe custom-data hooks + marker-side bottom anchor + placement diagnostics`，可与 1.5.4-rc1/rc2 区分。
- NB 共享、去重、`-R`、回档恢复与原有 Ping 行为保持不变；线协议、身份规则与去重规则不变。
- Thunderstore 包依赖与安装说明中的前置核心同步为 `HawChow-HawCore-1.3.28`（插件声明的最低运行版本仍为 HawCore ≥ 1.1.0，DLL 未改）。
- 反馈渠道：[qingju.me](https://qingju.me) ｜ 开黑语音频道：[小黑盒语音](https://chat.xiaoheihe.cn/in1wpsjd)。

## 1.5.4 — 2026-12-29

- 修复加载阶段栈溢出风险：移除 `ItemInLevel.OnCustomDataUpdated` 基类与 3 个派生拾取物上重复新增的 Harmony 挂接，以及指向与 `ItemInLevel.OnCustomDataUpdated` 共享空桩的 `ItemReplicationManager.OnItemDeSpawn` 挂接及其无调用的索引方法；自定义数据更新继续由原有的 3 个派生补丁转发，经现有回调与索引实时可用性读取只处理一次；其余生命周期挂接、NB 线协议与身份规则不变。启动日志新增 `[DIAG] startup: harmony patchall begin/done` 与 `init complete` 打点，构建标识为 `[DIAG] build: 1.5.4-rc2 stack-safe custom-data hooks + marker-side bottom anchor + placement diagnostics`。
- 进关加载和会话标记不再做全场景对象查找：物品、8 类设施、容器与区域改由原生生命周期事件维护索引，并在加载、回档、重连时按帧内时间预算从原生复制列表、已知容器和原生区域列表补漏。
- NB 会话标记的本地显示、队友收发、跨区/跨维度、开箱、终端与聊天命令、回档恢复与线协议保持不变；无法立即匹配的条目改为有界重解析，不会因为索引尚未就绪而丢掉。
- 每关输出一行 `[NB] index:` 诊断（来源计数、注册存量、累计耗时、单帧峰值、未就绪或错误），可与 1.5.3 的准备日志对照；不写物品名或玩家信息。
- 反馈渠道：[qingju.me](https://qingju.me) ｜ 开黑语音频道：[小黑盒语音](https://chat.xiaoheihe.cn/in1wpsjd)。

## 1.5.3 — 2026-12-22

- 降低进关加载阶段准备物品标记时的瞬间卡顿：同一帧不再连续创建多个标记，场景查找与标记创建分开处理，标记创建按每帧的时间预算逐步完成。
- 进关后的标记覆盖范围，以及去重、重置、再次进关、回档和开关标记的行为都保持不变。
- 准备完成时的那条诊断日志会附带查找与标记创建各自耗时和较慢的类型，方便反馈卡顿发生在哪一步。

## 1.5.2 — 2026-12-22

- 可以在关卡里随时开关物品标记。关闭后标记会隐藏，再次开启时会按当前的发现状态显示。
- 配合 HawCore 1.1.5，关闭共享网络会停止收发队友标记，保留自己标过的物品。重新打开后可继续共享。
- 补回缺失的图标组目录后会自动刷新，无需重启游戏。

## 1.5.1 — 2026-12-22

- 降低标记在关卡内的固定帧开销，标记显示、刷新、物品发现、透明度和配置默认值都不变：同一物理帧里所有可见标记共用的“玩家是否在瞄准”状态改为每个物理帧只读一次，不再由每个标记各自重复读取；新物理帧、本机玩家变化或帧时间不可读时会重新读取。
- 离线回归新增物理帧共享读取的检查与调用次数对比，全部通过。

## 1.5.0 — 2026-12-21

- **硬依赖 HawCore ≥ 1.1.0**（`HawChow.HawCore` / 包 `HawChow-HawCore-1.1.0`）：`/NB` 会话标记的 Steam 大厅能力发现、发布账本、逐队友握手、带外 P2P 收发与门控已下沉到 `HawCore.dll`；本包只保留标记领域与旧线路格式（`imnb1` 能力文本、自有通道号、旧字节不变），不再自带第二份 `HawCore.dll`，包清单依赖改为 `BepInEx-BepInExPack_GTFO-3.2.4` 与 `HawChow-HawCore-1.1.0`。
- **配置改存 HawCore 全局模组配置**：`%USERPROFILE%/AppData/LocalLow/GTFO_HawCore/ItemMarkerProMax.cfg`，全部中文章节/键/说明：`[图标] 图标组`、`[标记] 透明度倍率`、`[标记] 图标缩放倍率`、`[诊断] 放置诊断`；不再使用 `BasePlugin.Config`。禁用该模组时配置仍绑定且可编辑（只是不装补丁、不建运行时）。需要重启生效，主开关在「模组设置 → 辅助 → ItemMarkerProMax」。
- **旧配置兼容**：旧版 `BepInEx/config/QingJu.ItemMarkerProMax.cfg` 只读，不改写；全局配置还没有中文键时，从旧文件的 `[Icons] IconGroup`、`[Markers] OpacityMultiplier`、`[Markers] IconScaleMultiplier`、`[Diagnostics] MarkerPlacement` 取值作为默认；全局配置已有中文键时以全局为准。
- **首次安装图标默认保持**：全局配置与旧 cfg 都不存在时写入模板并默认 `Helldivers2V2`；已有配置但没有图标组键时仍不加载任何组、显示游戏原生图标、不补写该键；留空仍是根目录模式。
- 热重载仍为轮询 0.5 s、保存后数秒内生效，回执 `[DIAG] config reloaded: opacity=… iconScale=…` 与失败行不变；离线回归 4093 断言全绿（`FAIL: 0`）。

## 1.4.7 — 2026-12-08

- 修复 NB 联机共享漏发资源包、消耗品的问题：固定槽位和生成复制器不可用时，使用拾取物自己的同步身份。接收端仍验证物品实例、节点、区与维度；身份无法确认的物品继续仅在本机标记。
- 主客双向实测：两次发送的条目分别全部应用（21/21、22/22），其中拾取物分别为 7/7、8/8。要共享新增的拾取物条目，双方均需更新；旧版仍能接收认识的设施条目。

## 1.4.6 — 2026-12-07

- `/NB` 会话标记改为**同区同维度全区常亮**：删掉 1.4.5 的距离门（默认 30 m）与显隐刷新里的距离项，只要标记与发令者同区同维度就显示，跨区或跨维度隐藏、走回来或回到本层自动复显。判定仍然只在唯一写入口 `ItemMarkerBase.AttemptInteract` 里做，事件、`ForceUpdate` 与设施自身回调都绕不过去；显式 `ZONE_n` 仍只标记目标区的实例。
- 玩家自己已经发现的物品仍走原规则：会话证明不再满足时不会把玩家已发现（含已开箱）的标记一起隐藏，`-R` 只清 NB 会话来源。条目、同局共享与检查点语义不变。
- 本地回归 4073 项全绿（`PATCH_TARGETS=22/22 MATCH`、`DEP_AUDIT=PASS`、`FAIL: 0`），Release 构建 0 警告 0 错误。
- TOA（TOA Heavy Industries）实机实测通过：同屏 9 个标记跨 24 m–107 m、分处多个区同时常亮，无距离裁剪。实测截图已加入模组详情页。
- 已知边界：进关后第一次 `ItemMarkerHost.Update` 有一次性的 NB warmup 扫描（实测约 125 ms，日志 `[NB] warmup: phase=Loading examined=<n> hosted=<n>`），之后不再重复；这是加载期一次性开销，不影响关卡内帧率。

## 1.4.5 — 已发布

- 图标组配置生命周期：**全新安装**（第一次生成 cfg）时插件把 `IconGroup = Helldivers2V2` 写进新 cfg 并使用它；**已存在的 cfg 没有这个键**（被删除、被注释或不在 `[Icons]` 节）时不再绑定/补写默认值，也不沿用上一次内存里的主题，标记显示游戏原版图标；运行中把键删掉同样退回原版（配置对象会保留旧值，所以以文件文本为准）。显式空值仍是根目录模式。配置的组名未知、含路径分隔符/`..`、或组目录不在磁盘上时，1.4.4 会按 `Helldivers2V2 → Helldivers2 → Minecraft` 顺序回退，`IconManager` 还会再自行重试一次 `Helldivers2V2`，并在什么都没加载时把 `CurrentGroup` 报成 `Helldivers2V2`。现在解析结果直接标记为不可用：不加载任何组、不沿用上一次加载的组，该物品保持游戏原生图标；改回已安装的组名后自然恢复。默认组仍是 `Helldivers2V2`（缺键/新装时使用），留空仍是“直接读 Assets/icons 根目录”的合法模式。
- 热重载：`ConfigReloadPlanner` 记录上一次真正应用过的配置值，避免一个不可用的组在每次配置文件变化时被重复应用（重复销毁/重建全部 sprite 并重复写警告）。
- NB 物品放置证明：物品的节点链新增“所属容器的原生 `iLG_ResourceContainer_Core.SpawnNode`”（容器自身在关卡里的登记节点，与容器本体标记同源），放在实例自身节点、终端物品 `SpawnNode` 之后、父区域之前。此前容器内物品常常既无自身 course node 又无终端物品，只能靠父区域兜底，`IdentifiedForSharing` 因此判为“本机可见、不上线”。身份规则不变：槽位不可证且无复制键的容器物品仍是本机标记，跨端匹配仍要求节点/区/维度/身份全等。
- 诊断：`[NB] share` 追加 `kinds=<种类>=<本地>/<上线>`（10 种登记类型逐项计数），`[NB] receive` 追加 `duplicate=` / `unmarkable=` / `items=` / `facilities=`。此前 `applied=0 unresolved=0` 无法区分“重复包”“对上了但当前不可点亮”“只收到设施”，也看不出物品条目到底有没有到达。仅计数，不写物品名、玩家 ID、容器或路径，行数上限不变。

## 1.4.3 — 本地候选（未发布，待大厅实测）

- 大厅和无大厅状态不再运行玩家物品碰撞扫描。进矿后的普通发现保持原行为，并保留 1.4.2 的标记空值保护。

## 1.4.2 — 本地候选（未发布，待实机复测）

- 标记尚未创建或已经销毁时跳过透明度更新，避免固定更新反复抛出空引用。保留普通和瞄准状态各自的透明度基准；不改变 NB、Ping 或物品发现规则。

## 1.4.1 — 本地候选（未发布，未安装）

- 修复 `/NB` / `NB` 发令后“瞬间掉一百多帧、过一会儿才恢复”：删掉闭箱逐件的可见脉冲，以及它依赖的 `NavMarkerLayer.AfterCameraUpdate` 后置 alpha hook（每帧对每个脉冲标记写一次 `NavMarker.SetAlpha`）、脉冲注册表与 `FixedUpdate` 的第二次 alpha 写入。标记不再闪烁，也不再有逐帧 alpha 写。开箱的正常揭示、闭箱逐件的可标记范围完全不变。
- NB 新增的展示层改为**一个统一空间门**：只有“带会话标记且玩家自己尚未发现”的标记需要满足 **同区 AND 同维度 AND 距离 ≤ 该标记自身配置的可见距离**（默认 30 m，沿用 `m_markerVisibleWorldDistance`，不新增配置）才上屏；超出范围 / 跨区 / 跨维度的 NB 标记与未标记一样消失，走回来、回到本区或本层自动恢复。判据在唯一写入口 `ItemMarkerBase.AttemptInteract`（Show 降级为 Hide），事件、`ForceUpdate`、设施自身回调都无法绕过；显式 `ZONE_n` 仍只标记目标区的实例，但不再越区显示；条目、同局共享与检查点语义不变。
- 显隐刷新改为“先在本机缓存玩家位置/区/维度（0.2 s 一次，无标记时不采样），再只遍历当前带 NB 标记的标记集合”，每个标记一次判决：先区/维度短路，再算距离，再复用标记自己的 `SessionMarkEligible`/`SessionMarkUsable`（刚开过的门、已拾取的物品不会被下一次巡检重新点亮）。命令同帧生效；重复命令不再重写标题、不再对相同可见状态重复写入。
- Ping 的强显窗口改为在显示之前打开，原生 Ping 的临时显示不再被这道门吞掉；普通已发现标记、原生主题/大小/透明度、`-R`、回档、热重载行为不变。
- 扫描侧的纯开销优化（无语义变化）：真实节点已证明区时不再读 `FloorItemLocation`；设施先用 `TryFacilityKindFor` 拒掉不相关类型再读节点/终端/坐标；命令目标区的 `ID` 每条命令只读一次。`[DIAG] session command:` 一行追加 `shown=`（当前实际显示数）与 `scanMs=` / `applyMs=` / `shareMs=` 三段耗时，仍默认关闭、整场最多 32 行。
- 版本统一为 1.4.1（`PluginInfo`、csproj、Thunderstore manifest、`Verify.ps1`、`port-manifest.json`、回归守卫）；历史目录、旧正式 `bin/Release` 与已发布 ZIP 不动。

## 1.4.0 — 本地候选（未发布，未安装）

- 修复出生区（`LG_Zone.ID` 为 0 的合法区）里 `/NB` 的会话标记被判成“区不可证”而整区不显示、并把玩家已经发现的标记一起隐藏的问题：`0` 不再当作“未知区”，未知区改用显式 sentinel（`SessionMarkVisibility.UnknownZone`）；发令者所在区/维度改为按真实位置回退（脚下 course node → 上次进入区；agent 维度 → node 维度），不再只看 zone 触发器。
- NB 只作为**附加来源**：会话证明无法满足时不再隐藏玩家已自行发现（含已开箱）的标记，三个可见性门与 item 自身 update 统一走 add-only 规则；`-R` 仍只清会话来源。
- 未开箱容器内**每一件**物品的标记改为可见脉冲：在自己的 alpha 基准上于 25% ~ 100% 之间变化，周期约 0.83 s；写 alpha 接到游戏 native 的 `NavMarkerLayer.AfterCameraUpdate` → `NavMarker.SetAlpha` 实际绘制路径（postfix，仅遍历脉冲集合），因此游戏自身的淡出与图层写入不会再覆盖它。开箱事件按实例结束该箱所有脉冲；容器“是否未开箱”只按真实状态判定，读不到就不脉冲。
- 每条命令不再重复整套全场景重搜：每个关卡只做一次有界扫描（首次命令照样可用；关卡生成期间不缓存），其余命令复用该结果，不再逐条命令 `FindObjectsOfType`/`AddComponent`。`[Diagnostics] MarkerPlacement` 打开时每条命令追加一行 `[DIAG] session command:`（区 id/维度/选中/脉冲/扫描计数，整场上限 32 行），关闭时零输出。
- 版本统一为 1.4.0（`PluginInfo`、csproj、Thunderstore manifest、`Verify.ps1` / `Build-Package.ps1`、回归守卫）。1.2.0 及更早的记录保持不变。

## 1.2.0 — 2026-11-05

- 图标大小改为按**可见主体**归一：加载 sprite 时用 alpha 边界（透明边界）测量一次主体包围盒，再按主体尺寸等比折算 pixels-per-unit，让留白不同的自定义图标在画面里等高；整张图等比缩放，不裁剪、不重采样、不改 PNG 字节与长宽比。
- 新增近距离封顶：以约 2 m 作为"近距离最大"基准，2 m 以内按距离反比收小，2 m 及更远不再变化，避免贴脸时标记被放大。
- cfg 热重载：每 0.5 s 轮询一次 `BepInEx/config/QingJu.ItemMarkerProMax.cfg`，保存后数秒内生效、无需重启；成功判据为日志 `[DIAG] config reloaded: opacity=<生效值> iconScale=<生效值>`，读取失败时保留已生效的值并在下一次轮询重试。
- 已知边界：Sliced 样式（drawMode 1）与缺图回落时使用的游戏原生图标不参与可见主体归一，尺寸仍由各自样式决定。

## 1.1.1

- Minecraft 图标组包含 43 款独立造型，对应 66 条物品定义。钥匙卡、荧光棒等同类变体共用图形，并按游戏中的物品颜色显示。
- 可通过 `[Icons] IconGroup` 切换图标组。修改配置后会立即重载图标并刷新已放置的标记，无需重启游戏。
- 物品与设施标记沿用上游 Hikaria ItemMarker 1.1.0 的判定逻辑；依赖仍为 BepInExPack_GTFO 3.2.3。

## 1.1.0 — 2026-10-16

- 将上游 Hikaria ItemMarker 1.1.0 移植为独立的 BepInEx IL2CPP 插件。
- 移除 TheArchive、Hikaria.Core、DropItem 等运行时依赖。
- 保留上游的物品与关卡设施标记逻辑，并改用 BepInEx 提供日志和本地化服务。

## 1.0.5 — 2026-10-15

- 新增有行数上限的标记诊断日志，每次会话最多记录 30 行，用于排查标记显示但无法拾取的情况。
- 延续 1.0.4 的容器物品判定与空资源包处理。

## 1.0.4 — 2026-10-15

- 修复容器内错误显示的物品标记：只有游戏允许拾取的物品才会显示。
- 空资源包不再作为可拾取资源标记，数量标签不再显示为 `×0`。
- 开箱揭示改为按物品归属和可用状态筛选。

## 1.0.3 — 2026-10-15

- 修复资源箱或资源柜的 Ping 错误关联附近物品标记的问题。
- 更新物品列表图标。

## 1.0.2 — 2026-10-15

- 更新物品列表图标；功能和依赖不变。

## 1.0.1 — 2026-10-14

- 移除周期性全场景补扫，改为进入关卡或恢复检查点后补扫一次。
- 扫描器改用复用缓冲区的 `SphereCastNonAlloc`。
- 缓存旧版图标探测所需的反射结果，并按实例 ID 判断，减少重复开销。

## 1.0.0 — 2026-10-14

- 发布独立的 BepInEx IL2CPP 插件，名称为 ItemMarkerProMax，GUID 为 `QingJu.ItemMarkerProMax`。
- 移除 TheArchive、Hikaria.Core、DropItem 等运行时依赖。
