# ItemMarkerProMax

为 GTFO 中已发现的物品和关卡设施显示导航标记。标记会显示对应图标与名称。插件基于上游 Hikaria ItemMarker 1.1.0 移植，作为独立的 BepInEx IL2CPP 插件运行。

> 反馈渠道：[qingju.me](https://qingju.me) ｜ 开黑语音频道：[小黑盒语音](https://chat.xiaoheihe.cn/in1wpsjd)

## 功能

- **拾取物标记**：资源包、消耗品、任务物品、钥匙卡等已发现的物品会显示在导航标记中。消耗品标记可显示剩余使用次数。
- **设施标记**：支持终端及终端物品、反应堆、舱门控制器、发电机、HSU、HSU 激活器、安全门需求提示和消毒站。
- **图标组切换**：内置三套图标 `Helldivers2V2`（默认，绝地潜兵 2 II · 战备图标）、`Helldivers2`（绝地潜兵 2 I · 物品剪影）与 `Minecraft`，各 43 张、覆盖 66 条定义。可在配置中切换图标组；配置保存后数秒内生效（插件每 0.5 s 轮询一次 cfg，无需重启游戏）并刷新已放置的标记，日志回执为 `[DIAG] config reloaded: opacity=… iconScale=…`。
- **沿用游戏状态**：容器内容与数量取自游戏数据。插件不改变资源生成、容量或拾取规则。

## 三套内置图标

`Assets/icons/` 随包提供三套完整图标，每套 43 张 256×256 PNG，文件名相同并覆盖全部 66 条物品定义。三套是不同美术主题，同名文件不要求逐像素相同。

| 图标组 | 风格 | 说明 |
| --- | --- | --- |
| `Helldivers2V2` | 绝地潜兵 2 II · 战备图标 | 默认组（新装或 cfg 缺少 `IconGroup` 键时使用） |
| `Helldivers2` | 绝地潜兵 2 I · 物品剪影 | 显式设置 `IconGroup = Helldivers2` |
| `Minecraft` | Minecraft 材质 | 显式设置 `IconGroup = Minecraft` |

已有 cfg 的显式值保持原样，不做迁移。组名未知、含路径分隔符/`..` 或组目录缺失时**不回退到别的组**：不借用默认组或其它内置组，写一条警告，标记继续显示游戏原生图标；把配置改回已安装的组名后数秒内生效，补回缺失的图标组目录后也会自动加载。

## 本局标记：`NB` / `/NB`

- 在终端输入 `NB` 按终端所在区标记；在聊天输入 `/NB` 按自己所在区标记。`NB RES` 筛资源包，`NB CON` 筛消耗品，`-R` 只清本局 NB 标记，不影响普通发现。
- 资源包、消耗品和设施标记可共享给发令时已在本局的兼容队友。共享完整的拾取物标记需要双方更新；无法确认身份的物品只在本机显示。接收端用自己的图标配置，不传输图片。

- 共享准备与首次扫描（1.5.6）：没有兼容接收端时，跳过共享准备中的条目过滤、分块缓冲与线格式序列化（仍按现有能力协议确认会话与成员），此时不编码、不发送、不递增共享序号；有兼容接收端时仍按原协议编码并逐端发送，线格式、序号、重试退避与接收端结果不变。首次 NB 同步扫描复用收集阶段已读出的区 ID、区显示编号、维度与节点 ID，放置已排除的实例跳过名称与键读取，设施位置身份只读取一次。以上仅优化共享准备与扫描读取，本地标记的显示、选择、身份与去重不受影响。
- 加载与显示（1.5.5）：图标在 1.5.4 已改为插件启动加载时读取；进关电梯后段的索引补齐在 1.5.4 起按原生列表分帧进行，1.5.5 进一步把 NB 新增标记的显示分摊到多帧，并增加有界计时。本轮未做双端实机验证，不承诺实际改善。共享、去重、`-R`、回档恢复与原有 Ping 行为保持不变。

## 依赖

- 必需：**BepInExPack_GTFO 3.2.4**。
- **硬依赖：HawCore ≥ 1.1.0**（Thunderstore 包 `HawChow-HawCore-1.3.28`，GUID `HawChow.HawCore`）。会话标记共享用到的 Steam 大厅能力发现、逐队友握手、逐条收发与门控都在 `HawCore.dll` 中；缺少 HawCore 时 BepInEx 会拒绝加载本插件。HawCore 是包依赖，不随本包分发第二份 `HawCore.dll`。
- 不需要 TheArchive、Hikaria.Core、DropItem 或 GTFO-API。

## 安装

1. 通过 mod manager 安装；也可以把压缩包中的 `BepInEx/plugins/ItemMarkerProMax/` 解压到 GTFO 游戏目录。
2. 确认已安装 BepInExPack_GTFO 3.2.4（以及硬依赖 `HawChow-HawCore-1.3.28`），然后启动游戏一次，让 BepInEx 生成配置文件。
3. 图标位于 `BepInEx/plugins/ItemMarkerProMax/Assets/icons/`。手动更新时保留完整插件文件夹，让 DLL 与 `Assets`、`Settings` 相邻；不要把 DLL 单独放到 `plugins` 根目录。

## 配置

配置文件：HawCore 全局模组配置 `%USERPROFILE%/AppData/LocalLow/GTFO_HawCore/ItemMarkerProMax.cfg`（节/键全部为简体中文，跨所有游戏档位共享；位于「模组设置」→「辅助」→ ItemMarkerProMax，可在局内切换）。

| 配置项 | 默认值 | 旧版别名 | 说明 |
| --- | --- | --- | --- |
| `[图标] 图标组` | `Helldivers2V2` | `[Icons] IconGroup` | `Assets/icons/` 下的图标组文件夹名（内置 `Helldivers2V2` / `Helldivers2` / `Minecraft`） |
| `[标记] 透明度倍率` | `0.80` | `[Markers] OpacityMultiplier` | 8 类标记的透明度倍率，取值 `0` ~ `1` |
| `[标记] 图标缩放倍率` | `0.85` | `[Markers] IconScaleMultiplier` | 8 类标记的图标大小倍率，取值 `0.25` ~ `2` |
| `[诊断] 放置诊断` | `false` | `[Diagnostics] MarkerPlacement` | 放置诊断日志开关（默认关） |

旧版配置 `BepInEx/config/QingJu.ItemMarkerProMax.cfg` 不会被改写：首次启动时若全局配置里还没有某个键，会读取旧文件的 `[Icons] IconGroup`、`[Markers] OpacityMultiplier`、`[Markers] IconScaleMultiplier`、`[Diagnostics] MarkerPlacement` 作为升级别名并沿用其值；之后以全局配置为准（先查中文键，再查旧英文键）。
填写文件夹名即可，大小写不敏感；首尾空格、多余引号和 `.png` 后缀会被忽略。留空时读取 `Assets/icons/` 根目录中的图标（默认的 9 张上游 PNG），这与“cfg 里没有这个键”不同：**全新安装**（第一次生成 cfg）会写入并默认使用 `Helldivers2V2`；**已存在的 cfg 若没有这个键**（删除/注释/写在别的节）不加载任何图标组，标记显示游戏原版图标，插件也不会补写这个键。目录不存在、组名未知或名称含路径分隔符、`..` 等非法内容时不加载任何图标组，写一条警告，标记显示游戏原生图标。

要添加自定义图标组，把 PNG 文件放入 `Assets/icons/<组名>/`，文件名与物品定义中的图标名对应，再将 `IconGroup` 改为该组名。单个图标缺失时会保留游戏原有图标。

**标记外观（`[Markers]`）**：两项都是倍率，默认略透明；尺寸上的"略小"对三套内置组（`Helldivers2V2` / `Helldivers2` / `Minecraft`）的 256×256 原图都成立，根目录那 9 张 128×128 图默认反而约为旧版的 1.7 倍（见下条）。

- `OpacityMultiplier` 乘在每个标记自身的正常/瞄准透明度上：正常 0.9 × 0.80 = 0.72，瞄准 0.4 × 0.80 = 0.32。两个基准各自缩放，颜色与瞄准时的相对淡化不变；设为 `1.0` 即精确恢复原本的 0.9 / 0.4。
- `IconScaleMultiplier` 乘在同一个基准数值 0.4 上，本模组管理的 8 类标记（物品、终端及终端物品、发电机、舱门控制器、HSU、HSU 激活器、安全门、消毒站）共用：默认 0.4 × 0.85 = 0.34；设为 `1.0` 时全部类型统一回到 0.4。`0.4` 就是旧 Minecraft 图标的尺寸，所以**对三套内置组里的 256×256 原图**，默认效果是旧版的 0.85 倍（略小）；但根目录那 9 张 128×128 图在画布归一化后由旧版 2 世界单位变成 4 单位，再乘 0.85 ⇒ **约为旧版的 1.7 倍（变大，不是略小）**。旧的"安全门单独用更小尺寸"已取消。倍率只改显示大小，不拉伸长宽比，不改 PNG 素材、标题、Pin 与发现逻辑。
- **自定义图标画布已归一化**：`Managers/IconManager.cs` 用 `Framework/IconSpriteGeometry.cs` 按画布推导 pixels-per-unit（`max(宽,高) / 4`），本模组加载的每张 sprite 最长边都等于 4 世界单位：256×256 → 64 ppu、128×128 → 32 ppu、512×512 → 128 ppu、64×64 → 16 ppu。ppu 两轴相同、矩形仍取整张贴图，非方形图保持原比例不拉伸；不裁剪、不重采样、不改颜色/alpha/材质，磁盘 PNG 只读。无效画布（宽或高 ≤ 0，或 > 16384）会被跳过并告警，该标记继续显示游戏原生图标。
- **可见主体归一化（Simple 路径）**：自定义 PNG 的可见内容（alpha ≥ 128 的包围盒）在**加载 sprite 时**测量一次（不每帧扫描），并按"装进用户 ~2 m 画面里的 224×176（对 256 基准）参考框"折算成一个各向同性倍率 `factor = min((224/256)/(bboxW/maxCanvas), (176/256)/(bboxH/maxCanvas))`，夹在 `[176/256, 224/176]`，乘进 pixels-per-unit。用户实测的三张 256 PNG 因此变为工具 `127_AmmoPackTool` **0.785714**、弹药 `101_AmmoPackWeapon` **0.846154**、医疗 `102_MediPack` **1.0**，三者可见高度都等于 176/256 × 4 = **2.75 世界单位**（旧版为 84/78/66，即 1 : 0.929 : 0.786）。整张图等比例，**长宽比不变**、不拉伸不裁剪、不改 PNG 字节与贴图矩形，也**不会把图标放大到超出该参考框**；**满铺无留白的图**（内容占满画布）会被缩到 `176/256 = 0.6875` 倍画布，这是"装进参考框"的预期结果。空透明/坏图/16-bit/隔行/调色板/带 `tRNS` 颜色键的图安全回退为 factor 1（旧画布归一化）并各告警一次；测量被隔离（自带 try/catch），运行时解码器不可用或抛异常时只回退画布归一化、sprite 照常创建。**未覆盖**：Sliced 样式（drawMode 1、size 120、border 0）由 `renderer.size` 决定、忽略 sprite ppu，本倍率对其无效；缺图回落用的游戏原生 sprite 同样不受影响。
- **近距 2 m 封顶**：游戏每帧只写 marker 根（`prefab 初始缩放 × max(1 - min(距离/m_markerDisMax, 1), m_markerScaleMin)`，反汇编已核实；这两个字段模组只读、不写全局），模组写的是 `m_iconHolder`。所以距相机 < 2 m 时把 holder 乘 `min(1, s(2 m)/s(距离))`，2 m 及更远为 1（与旧版一致）。默认倍率下：2 m ⇒ 0.3400、1 m ⇒ 0.3283、0 m ⇒ 0.3173。每次都由配置基准绝对重算，不累乘；相机缺失或距离无效时退回 1（即今天的行为）。**边界（数值已核对）**：`s(2 m)=0.933333`、`s(0)=1`，故 2 m→0 m 原生根仍会长大约 **7.1%**，本项正好抵掉它（holder 0.34 → 0.317333，0 m 时小约 **6.7%**）；`s(d)` 在 **18 m** 就触底 `m_markerScaleMin=0.4`，30 m 只是 `m_markerDisMax` 距离项饱和点。
- **标题与 Pin 不受倍率影响（按类型保留旧基准）**：`NavMarkerGeneric` 里标题是 `IconHolder` 的子物体，而图标倍率写的就是 holder 的缩放。因此本插件在写入前一次性捕获 prefab 标题的 localScale / localPosition，之后按"该标记自己的旧 holder 基准 / 当前 holder"反向补偿：普通标记按旧 0.4 基准，**安全门按其旧 0.275 基准**（标题世界尺寸恒为 `0.275 × 1.75 = 0.48125`，偏移恒为 0.275 × 原偏移），而不是普通标记的 0.7；图标本身仍统一用 0.4 基准。安全门的 1.75 作为基准声明保留、配置变化后仍生效；Pin 位于 marker 根下，不受影响；marker 根（游戏的距离缩放曲线）从不改写。
- **仍未实现（跨样式等大）**：七类设施标记使用游戏原生 sprite，其样式子物体各自带局部缩放（门/HSU 45、终端与舱门控制器 50、敌人 54、弹药包与旧门 60，最多差 1.333 倍），sprite 的 pixels-per-unit 也不同（2.0 / 1.28 / 1.0），其中 6 个样式是 Sliced（size 120、border 0），真实尺寸只能运行期读取。因此"全部 8 类在同一距离下屏幕像素等大"**尚未实现、也未实测**；目前只保证 ①8 类共用同一缩放输入、②自定义图 sprite 彼此等大、③标题/Pin/距离曲线不受影响。另：缺图回落时使用的原生通用图标是 653 px @ 100 ppu（6.53 单位），比自定义图（4.0 单位）大约 1.63 倍。建议进关卡对比物品/安全门并排尺寸、根目录与组模式差异、不同距离梯度、缺图回落、以及 Sliced 样式的真实尺寸。
- 两项保存 cfg 后数秒内生效（插件每 0.5 s 轮询一次配置文件，无需重启）：已放置的标记与之后新生成的标记使用同一倍率，也不会重载图标资源。配置回调与主线程之间通过一次性成对交接（单个私有锁）传递，不会读到半更新的值、也不会丢最后一次改动。越界值会被夹到合法范围，`NaN` 与无穷大会回退默认值。改完保存后日志会有一行 `[DIAG] config reloaded: opacity=<实际生效值> iconScale=<实际生效值>`；文件读失败时只报一行 `config reload failed; the values already in effect stay and the next poll retries: <异常>`，并在下一次轮询（0.5 s）自动重试，已在生效的值保持不变。

## 实测截图

### NB 同区同维度全区常亮（TOA 实测）

TOA（TOA Heavy Industries）局内实测：未普通发现的 NB 标记在同区同维度不受距离限制，也不自动过期。截图中 9 个标记同时显示，距离从 24 m 到 107 m。

![NB 同区全区常亮实测（TOA）](https://raw.githubusercontent.com/hawchou1995/HawChow-Mod-Assets/main/images/itemmarker/ItemMarkerProMax-nb-allzone-toa.png)

走出区外即隐藏，走回来自动复显；玩家自己已经发现的物品仍走原规则（发现后交回原生标记行为），`-R` 只清 NB 会话来源。

### 透明度对比

以下两张为 GTFO 关卡内的实测截图，观察距离约 3 m，除 `[Markers] OpacityMultiplier` 之外条件相同，用于对比透明度 0.75 与 0.25。图标按可见主体等高，所以两组截图里图标轮廓的实际尺寸一致，只有透明度不同。

![导航标记透明度 0.75](https://raw.githubusercontent.com/hawchou1995/HawChow-Mod-Assets/main/images/itemmarker/ItemMarkerProMax-navmarkers-opacity-0.75.png)

透明度 0.75：约 3 m 视距下标记仍清晰可辨，可见主体与 0.25 组等高。

![导航标记透明度 0.25](https://raw.githubusercontent.com/hawchou1995/HawChow-Mod-Assets/main/images/itemmarker/ItemMarkerProMax-navmarkers-opacity-0.25.png)

透明度 0.25：同一距离下标记更淡，只改变透明度，不改变图标尺寸与位置。

## 兼容性

本插件改用 BepInEx 处理日志、本地化、事件与协程；物品标记判定沿用上游 Hikaria ItemMarker 1.1.0。ResourceHelper 与本插件各自绘制标记，不会互相协调图标。

上游行为也会保留。例如，剩余量为 0 的资源包仍可能显示在标记中，标题可能出现 `×0`。这部分没有由本插件另行修改。

上游项目：[Hikaria ItemMarker](https://github.com/Mamizu1028/GTFO_ItemMarker)，作者 Hikaria / Mamizu1028。
