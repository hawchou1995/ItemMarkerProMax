# ItemMarkerProMax

为 GTFO 中已发现的物品和关卡设施显示导航标记的 BepInEx IL2CPP 插件。当前版本 **1.5.6**，基于上游 **Hikaria ItemMarker 1.1.0** 移植并独立维护。

- Thunderstore：`HawChow-ItemMarkerProMax`
- 反馈渠道：[qingju.me](https://qingju.me) ｜ 开黑语音频道：[小黑盒语音](https://chat.xiaoheihe.cn/in1wpsjd)
- 上游项目：[Mamizu1028/GTFO_ItemMarker](https://github.com/Mamizu1028/GTFO_ItemMarker)（作者 Hikaria / Mamizu1028，上游版本 1.1.0，移植基准提交 `5b147221326d48402a874e2f625c63f6ef15b871`）
- 前置核心：[HawCore](https://github.com/hawchou1995/HawCore)（Thunderstore 包 `HawChow-HawCore-1.3.28`，GUID `HawChow.HawCore`）

## 1.5.6 更新要点

- 无兼容接收端时，共享准备直接按现有能力协议（会话内、非本机、`imnb1` 能力匹配、重试预算允许）筛出接收端；一个接收端都没有时不复制/过滤待共享条目、不分配分块缓冲、不序列化数据报，不编码、不发送，也不递增共享序号，因此不会再报告无接收端时的“截断”。仍先确认会话、发布自身能力并刷新成员名单，不把未知成员当作无接收端。有兼容接收端时仍按原协议编码并逐端发送，线格式、序号递增、重试退避与发送结果保持不变；本地标记的显示、选择与去重不受影响。
- 首次 NB 扫描减少重复读取与无用计算：选中目标直接复用收集阶段已读出的区 ID、区显示编号、维度与节点 ID；设施维度只在需要判定跨区/跨层或构造选中目标时读取；放置已证明排除的实例不再读取显示名、终端键/标题；物品的公共名/原型名只在带词筛选或终端键为空时读取；设施位置身份只读取一次。目标选择、身份、去重、本地/共享划分与日志字段不变。
- 版本 1.5.6，依赖保持 `BepInEx-BepInExPack_GTFO-3.2.4` 与 `HawChow-HawCore-1.3.28`，文档链接与图标不变；启动构建标识为 `[DIAG] build: 1.5.6 scan/share prep trim + paced NB visibility + stack-safe custom-data hooks + marker-side bottom anchor + placement diagnostics`。

## 1.5.5 更新要点

- 把 NB 新增标记的隐藏→显示原生写入分摊到多帧：同一帧内命令、接收与周期刷新共享每帧至多 4 个的预算，其余标记排队并在后续帧逐批写入；标记隐藏、清除、回档、重置或销毁时立即取消其排队项，队列设硬上限且超限时立即显示不丢标记。
- 收包链路增加有界计时回执（`[NB] timing:`，每类每次运行至多 4 行）并改为按节点分桶解析，属于观测与开销优化，不承诺性能改善数字；本轮未做双端实机验证。
- 离线测试新增 `tests/NbShowPacerTests.cs` 的分帧调度行为检查；`scripts/Verify-NativeIndexLogs.py` 默认验收目标更新为 1.5.5，保留 1.5.4-rc2 legacy 契约（共 35 条合成自检用例）。
- NB 共享、去重、`-R`、回档恢复与原有 Ping 行为保持不变；线协议、身份规则与去重规则不变。

## 1.5.4 更新要点

- 进关加载和会话标记不再做全场景对象查找：物品、8 类设施、容器与区域改由原生生命周期事件维护索引，并在加载、回档、重连时按帧内时间预算从原生复制列表、已知容器和原生区域列表补漏。
- 修复加载阶段栈溢出风险：移除 `ItemInLevel.OnCustomDataUpdated` 基类与 3 个派生拾取物上重复新增的 Harmony 挂接，以及指向与 `ItemInLevel.OnCustomDataUpdated` 共享空桩的 `ItemReplicationManager.OnItemDeSpawn` 挂接及其无调用的索引方法；自定义数据更新继续由原有的 3 个派生补丁转发，经现有回调与索引实时可用性读取只处理一次。
- NB 会话标记的本地显示、队友收发、跨区/跨维度、开箱、终端与聊天命令、回档恢复与线协议保持不变；无法立即匹配的条目改为有界重解析，不会因为索引尚未就绪而丢掉。
- 每关输出一行 `[NB] index:` 诊断（来源计数、注册存量、累计耗时、单帧峰值、未就绪或错误），不写物品名或玩家信息；启动日志新增 `[DIAG] startup: harmony patchall begin/done` 与 `init complete` 打点。
- 完整变更见 [Thunderstore/CHANGELOG.md](Thunderstore/CHANGELOG.md)。

## 功能概览

- 为已发现的资源包、消耗品、任务物品、钥匙卡以及终端、反应堆、舱门控制器、发电机、HSU、HSU 激活器、安全门、消毒站等关卡设施显示导航标记。
- 内置 `Helldivers2V2`（默认）、`Helldivers2`、`Minecraft` 三套 256×256 图标组，各 43 张设计图覆盖 66 条物品定义；保留上游 9 张根目录图标供原生图标模式使用。
- 支持在关卡内随时开关物品标记；关闭后隐藏标记，重新开启时按当前发现状态显示。
- 支持会话标记共享（`NB` / `/NB`）：通过 HawCore 的大厅能力发现、Steam 握手与门控收发标记。双方版本需支持对应条目，共享不传输图片，接收方使用自己配置的图标组。

## 安装与依赖

- 依赖 `BepInEx-BepInExPack_GTFO-3.2.4` 与 `HawChow-HawCore-1.3.28`（硬依赖，缺少 HawCore 时 BepInEx 拒绝加载本模组）。包内不附带第二份 `HawCore.dll`。
- 安装包内 `BepInEx/plugins/ItemMarkerProMax/ItemMarkerProMax.dll` 与随附 `Assets`、`Settings` 到游戏对应目录即可。
- 配置保存在 HawCore 全局模组配置中（`%USERPROFILE%/AppData/LocalLow/GTFO_HawCore/ItemMarkerProMax.cfg`），所有游戏档位共用一份；旧版 `BepInEx/config/QingJu.ItemMarkerProMax.cfg` 只读，不会被改写。

## 配置与热重载说明

- 主要配置在「模组设置 → 辅助 → ItemMarkerProMax」中调整。透明度倍率 `[Markers] OpacityMultiplier` 默认为 0.80，图标倍率 `[Markers] IconScaleMultiplier` 默认为 0.85（0.4 × 0.85 = 0.34）。
- 图标画布已归一化：`Managers/IconManager.cs` 按 `max(宽,高) / 4` 推导 `pixelsPerUnit`，使本模组加载的 sprite 最长边对应 4 世界单位，256×256 原图对应 64 ppu；非方形图保持原比例。
- 标题按各类型旧基准补偿：普通标记按旧 0.4 基准，安全门基准 `0.275`，标题尺寸为 `0.275 × 1.75 = 0.48125`。安全门尺寸为 0.34 时仍保持该标题基准。
- 配置热重载由插件每 0.5 s 轮询一次文件变更，保存后数秒内生效。成功日志前缀为 `[DIAG] config reloaded:`，失败日志前缀为 `config reload failed; the values already in effect stay and the next poll retries: `，失败时保留已生效数值并在下一轮重试。
- 组名未知、含路径分隔符或图标目录缺失时不会借用其它组，标记保持游戏原生图标；改回合法组名后数秒内恢复，补回缺失的图标组目录后也会自动加载。
- 同距离下跨图标风格是否屏幕等大：屏幕像素等大尚未实现、未实测，实际观感以游玩为准。

## 从源码构建

工程目标框架为 `net6.0`，使用 C# 10。编译需要 GTFO 的 BepInEx `core` 与 `interop` 程序集，以及同级目录中的 HawCore 源码工程：

1. 将本仓库克隆为 `ItemMarkerProMax`，并将公共仓库 [hawchou1995/HawCore](https://github.com/hawchou1995/HawCore) 克隆到与它同级的 `HawCore` 目录（工程通过 `<ProjectReference Include="..\HawCore\HawCore.csproj" />` 引用 HawCore 源码，而不是复制预编译 DLL）。
2. 指定含 `BepInEx/core` 和 `BepInEx/interop` 的 GTFO 目录执行构建（示例中的路径请替换为你自己的目录）：

```powershell
dotnet build .\ItemMarkerProMax.csproj -c Release -p:GTFO_DIR=<你的 GTFO 目录>
```

也可通过环境变量或参数让验证脚本使用同一目录。发布构建关闭 PDB 生成，输出的 `ItemMarkerProMax.dll` 位于 `bin/Release/`。

## 测试与打包验证

运行离线验证脚本（需要 PowerShell、.NET SDK 与安装了 Pillow 的 `python`）：

```powershell
.\scripts\Verify.ps1 -GameDir <你的 GTFO 目录>
```

`Verify.ps1` 会依次执行 Minecraft 图标风格 Python 单元测试、Release 构建、`tests/ItemMarkerProMax.Tests.csproj` 自动化断言、包身份与图标哈希核对，并调用 `scripts/Verify-NativeAlias.ps1` 核对原生目标别名。也可以单独运行 C# 测试：

```powershell
dotnet run --project .\tests\ItemMarkerProMax.Tests.csproj -c Release -p:GTFO_DIR=<你的 GTFO 目录> -- .
```

确认验证通过后，可用 `.\scripts\Build-Package.ps1 -GameDir <你的 GTFO 目录> -OutputFile <输出 ZIP 路径>` 生成 Thunderstore 布局的 ZIP（输出目录默认使用 `PI_SCRATCH_DIR`，未设置时回退到系统临时目录）。本仓库不跟踪 `bin/`、`obj/`、`artifacts/` 或历史 ZIP 构建产物；也可直接在 Release 页面下载已核验的发布包。

## 目录结构

- `Features/`、`Handlers/`、`Managers/`：上游移植的功能、标记实现与图标管理。
- `Framework/`、`SessionMarks/`：BepInEx 宿主适配、图标组选择与热重载策略、会话标记共享与原生生命周期索引。
- `Localization/`：随程序集嵌入的本地化 JSON（保留上游字节）。
- `Assets/icons/`、`Settings/`：内置图标组与 66 条物品定义。
- `Thunderstore/`：包清单、说明文档、更新日志与列表图标。
- `scripts/`、`tests/`、`port-manifest.json`、`reports/icon-themes/`：图标设计规格、验证与打包脚本、自动化测试、上游移植映射及图标来源记录。

## 上游映射、素材与许可说明

- `port-manifest.json` 记录 17 个上游源文件与本地文件的 SHA-256 映射、22 处补丁目标、2 份本地化文件和 53 项上游资源哈希，测试会逐项核对映射完整性。
- 上游仓库与本移植均未附带开源许可证文件，本仓库不代为选择或添加许可证；上游代码相关权利归原作者 Hikaria / Mamizu1028 所有，引用或再分发时请自行确认上游授权。
- 图标说明：根目录 9 张 128×128 图标沿用上游素材（哈希基线见 `tests/legacy-root-icons.json`）；Helldivers2 / Helldivers2V2 图标组为对应主题素材，哈希基线见 `tests/helldivers-icons.json`；Minecraft 主题 43 张设计图的生成与映射记录见 `reports/icon-themes/` 与 `scripts/icon-designs.json`（生成记录中的 `http://127.0.0.1:8188` 仅为当时本地 ComfyUI 接口记录，非运行期网络请求）。相关游戏名称与图标主题权利归各自权利人所有。
