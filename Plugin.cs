using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using HawCore;
using Hikaria.ItemMarker;
using Hikaria.ItemMarker.Features;
using Hikaria.ItemMarker.Framework;
using Hikaria.ItemMarker.Managers;
using Hikaria.ItemMarker.SessionMarks;
using Il2CppInterop.Runtime.Injection;

namespace ItemMarkerProMax;

// Framework adaptation: upstream shipped as a TheArchive module ([ArchiveModule] + IArchiveModule).
// The code body stays the same; only the host changed - this BasePlugin registers the ported types,
// applies the ported patches and drives the ported Feature lifecycle. Hard dependency on HawCore 1.1.0:
// the Steam lobby capability / handshake / session layer lives in HawCore.dll (HawChow.HawCore).
[BepInDependency("HawChow.HawCore", ">=1.1.0")]
[BepInPlugin(PluginInfo.GUID, PluginInfo.NAME, PluginInfo.VERSION)]
public sealed class Plugin : BasePlugin
{
    internal const string SectionIcons = IconGroupConfigSource.Section;
    internal const string KeyIconGroup = IconGroupConfigSource.Key;
    internal const string SectionMarkers = "标记";
    internal const string KeyOpacityMultiplier = "透明度倍率";
    internal const string KeyIconScaleMultiplier = "图标缩放倍率";
    internal const string SectionDiagnostics = "诊断";
    internal const string KeyMarkerPlacement = "放置诊断";
    internal const string ModuleId = "ItemMarkerProMax";

    internal static readonly ItemMarker MarkerFeature = new();

    /// <summary>The loaded plugin instance; the static per-frame poll resolves it through here.</summary>
    internal static Plugin Instance;
    internal static bool MarkersEnabled { get; private set; }

    private static void ApplySharing(bool enabled)
        => SessionMarkRuntime.SetSharing(enabled && MarkersEnabled && HawSharingModule.Active);

    private static void ApplyMaster(bool enabled)
    {
        MarkersEnabled = enabled;
        ApplySharing(HawSharingModule.Active);
        foreach (var marker in ItemMarkerManager.SnapshotMarkers())
        {
            try { if (marker != null) marker.ApplyModuleVisibility(enabled); }
            catch (Exception ex) { Logs.LogException(ex); }
        }
    }

    // The global module config (HawCore: %USERPROFILE%/AppData/LocalLow/GTFO_HawCore/ItemMarkerProMax.cfg).
    // BasePlugin.Config is deliberately NOT used: it points at BepInEx/config/QingJu.ItemMarkerProMax.cfg and would
    // bypass the shared HawCore module settings (the editable global config of a disabled module).
    internal static ConfigFile ModuleConfig;
    private static string _moduleConfigPath;

    /// <summary>Hot reload: stats this mod's own config file, applies a change once and accepts its stamp once.</summary>
    private ConfigHotReloadCoordinator _configHotReload;

    // Load() keeps the entries the reload path re-reads, because the poll below is not a closure.
    private ConfigEntry<string> _iconGroup;
    private ConfigEntry<float> _opacityMultiplier;
    private ConfigEntry<float> _iconScaleMultiplier;

    public override void Load()
    {
        Logs.Setup(Log);

        // Read the files BEFORE HawCore's module registry creates/opens the global config: a fresh install writes a
        // template, while an existing file is the authority for "is the key present". Only a really absent global file
        // may get the fresh-install default.
        string globalConfigPath = ModuleConfigPath();
        bool globalFileExistedBeforeLoad = File.Exists(globalConfigPath);
        string globalConfigTextBeforeLoad = globalFileExistedBeforeLoad ? TryReadConfigText(globalConfigPath) : null;
        string legacyConfigPath = LegacyConfigFilePath();
        bool legacyFileExistedBeforeLoad = !string.IsNullOrEmpty(legacyConfigPath) && File.Exists(legacyConfigPath);
        string legacyConfigTextBeforeLoad = legacyFileExistedBeforeLoad ? TryReadConfigText(legacyConfigPath) : null;

        // Global module registry (HawCore): id ItemMarkerProMax, category 辅助, default on, live toggle.
        HawModule hawModule = HawSettings.Register(
            ModuleId,
            PluginInfo.NAME,
            "辅助",
            "为已发现的物品和关卡设施显示导航标记，支持 /NB 会话标记与队友共享。",
            true,
            restartRequired: false);
        ModuleConfig = hawModule.Config;
        _moduleConfigPath = ModuleConfig.ConfigFilePath;

        // Bind EVERY setting before the enabled check: a disabled module keeps its editable global config, so its
        // settings can still be changed. Object setup hooks run once even if the display starts off.
        const string iconGroupDescription =
            "选择当前使用的图标资源目录组，填写 BepInEx/plugins/ItemMarkerProMax/Assets/icons 下的文件夹名"
            + "（内置 Helldivers2V2（默认，绝地潜兵 2 II · 战备图标）、Helldivers2（绝地潜兵 2 I · 物品剪影）、Minecraft），"
            + "不区分大小写。留空表示直接读取 Assets/icons 根目录下的图片（默认的 9 张上游图标），这与“配置文件里没有本项”不同："
            + "全新安装（第一次生成配置文件）会写入并默认使用 Helldivers2V2；已存在的配置文件若没有本项（被删除、被注释或不在 [图标] 节；兼容读取旧 [Icons] IconGroup），"
            + "则任何图标组都不加载，标记显示游戏原版图标。组名未知、含路径分隔符或上一级目录、或组目录缺失时，不回退到别的内置组、"
            + "也不会沿用上一次加载的组：写一条警告，所有标记继续显示游戏原生的默认图标；把配置改成已安装的组名后数秒内生效，"
            + "补回缺失的图标组目录后，标记会自动重新加载该组。"
            + "保存配置文件后数秒内生效（插件每 0.5 s 轮询一次），无需重启游戏。"
            + "本项保存在 HawCore 全局配置 %USERPROFILE%/AppData/LocalLow/GTFO_HawCore/ItemMarkerProMax.cfg 的 [图标] 节；"
            + "旧版 BepInEx/config/QingJu.ItemMarkerProMax.cfg 的 [Icons] IconGroup 仍会被读取并沿用其值（旧文件不会被改写）。";

        IconGroupConfigState iconGroupState = IconGroupConfigSource.TryRead(globalConfigTextBeforeLoad, out string configuredIconGroup);
        if (iconGroupState == IconGroupConfigState.MissingEntry && !globalFileExistedBeforeLoad)
            iconGroupState = IconGroupConfigSource.TryRead(legacyConfigTextBeforeLoad, out configuredIconGroup);

        // Fresh install = neither the global file nor the pre-1.5 BepInEx config existed: the freshly written template
        // keeps Helldivers2V2. An existing file without the key stays vanilla (the game's own icons), and nothing is
        // written for that key.
        bool configFileExistedBeforeLoad = globalFileExistedBeforeLoad || legacyFileExistedBeforeLoad;
        IconGroupConfigDecision iconGroupDecision = IconGroupConfigSource.Decide(configFileExistedBeforeLoad, iconGroupState);
        string boundIconGroupDefault = iconGroupState == IconGroupConfigState.Present && configuredIconGroup != null
            ? configuredIconGroup
            : IconGroupSelection.DefaultGroup;
        ConfigEntry<string> iconGroupSetting = iconGroupDecision == IconGroupConfigDecision.Vanilla
            ? null
            : ModuleConfig.Bind(SectionIcons, KeyIconGroup, boundIconGroupDefault, iconGroupDescription);
        ItemMarker.ConfigureIconGroup(IconGroupConfigSource.ValueFor(iconGroupDecision, configuredIconGroup, IconGroupSelection.DefaultGroup));

        // [标记] are pure multipliers. Opacity multiplies each marker's own normal / ADS alpha, so 1.0 restores the
        // previous alpha exactly. Icon size multiplies one shared 0.4 baseline that all eight managed marker types use,
        // so 1.0 hands every type the old Minecraft icon size (4 world units). The custom PNG canvases are normalised by
        // IconSpriteGeometry (longest side always 4 units: 256->64, 128->32, 512->128 ppu), which is what makes the
        // mod's own icons equal. The title is a child of the icon holder in the prefab, so its captured local scale and
        // position are divided by "that marker's own historical holder baseline / current holder" (MarkerTitleGeometry):
        // ordinary markers keep 0.4, the security door keeps its old 0.275 (0.275 * 1.75 = 0.48125), while the icon itself
        // stays on the shared 0.4. Pin sits on the marker root and is never touched. Cross-style equality is NOT
        // implemented: the style children carry their own 45/50/54/60 chains, the sprites differ in ppu and six styles
        // are Sliced, so the README lists what is left to measure. Both keys are created with their default if an older
        // config lacks them; legacy [Markers] OpacityMultiplier / IconScaleMultiplier values are carried over.
        const string opacityMultiplierDescription =
            "本模组标记的透明度倍率：乘在每个标记自身的正常与瞄准透明度上（例如基准 0.9 × 0.80 = 0.72，瞄准基准 0.4 × 0.80 = 0.32），"
            + "不改变颜色与瞄准时的相对淡化。取值 0 到 1；1.0 精确恢复旧版透明度，数值越小越透明。"
            + "保存配置文件后数秒内生效（插件每 0.5 秒轮询一次配置文件），已存在和新生成的标记都会使用新倍率，无需重启游戏。"
            + "旧配置项 [Markers] OpacityMultiplier 仍会被读取并沿用其值（先查 [标记] 透明度倍率，再查旧英文键）。";
        const string iconScaleMultiplierDescription =
            "本模组标记的图标大小倍率：8 类标记共用同一基准数值 0.4（旧 Minecraft 图标尺寸），再乘该倍率。默认 0.4 × 0.85 = 0.34，"
            + "即旧 Minecraft 图标的 0.85 倍；设为 1.0 时恢复旧 Minecraft 原尺寸，全部类型统一为 0.4。取值 0.25 到 2。"
            + "本模组加载的自定义图片已做画布归一化：最长边统一为 4 世界单位（256 像素图每单位 64 像素、128 根图每单位 32 像素、512 图每单位 128 像素，"
            + "非方形按最长边且保持原比例、不拉伸），因此不同画布的自定义图标在同一倍率下等大。"
            + "倍率只缩放图标：标题会按“该标记自己的旧容器基准 / 当前容器”反向补偿 —— 普通标记按旧 0.4 基准，"
            + "安全门按其旧 0.275 基准（0.275 × 1.75 = 0.48125，偏移也是 0.275 × 原偏移），图标仍统一用 0.4 基准；"
            + "Pin 位于 marker 根下，不受影响；标记根（游戏的距离缩放曲线）从不改写。"
            + "七类设施标记使用游戏原生贴图，其样式子物体各自带 45/50/54/60 的局部缩放、贴图每单位像素数也不同"
            + "（2.0 / 1.28 / 1.0），其中 6 个是九宫格（尺寸 120）样式，因此“跨样式完全等大”尚未实现、也仍未实测；"
            + "自定义图片的可见主体（透明度不低于 128 的包围盒）在加载贴图时测量一次，按约 2 米画面里的 224×176（对 256 基准）参考框折算为各向同性倍率，夹在 176/256 到 224/176 之间，工具、弹药、医疗约为 0.786 / 0.846 / 1.0，三者可见高度同为 2.75 世界单位，且不会放大到超出该参考框；长宽比、图片字节与贴图矩形不变。满铺无透明留白的图（内容占满画布）会被缩到 176/256 = 0.6875 倍画布，这是“装进参考框”的预期结果。空透明、坏图、16 位、隔行、调色板与带透明颜色键的图安全回退为画布归一化；若该测量在运行时不可用或抛异常，只回退为画布归一化且图标照常生成。"
            + "近距小于 2 米时图标不再随原生根距离曲线继续放大：容器乘 2 米处曲线值除以当前距离处曲线值（2 米及更远不变），参数从 NavMarkerLayer 只读、不写全局。按已核实曲线：s(2 米)=0.933333、s(0)=1，故 2 米到 0 米原生根仍会长大约 7.1%，本项正好抵掉它（容器 0.34 变为 0.317333，即小约 6.7%）；曲线在 18 米即触底 m_markerScaleMin 0.4，30 米只是距离项的分母饱和点。九宫格样式（drawMode 1、size 120）由 renderer.size 决定、忽略贴图每单位像素数，本次未覆盖。"
            + "已实现的是共用同一缩放输入与自定义图画布等大。实际观感需进关卡确认（跨样式等大仍未实测）。"
            + "保存配置文件后数秒内生效：插件每 0.5 秒轮询一次配置文件，已存在和新生成的标记都会使用新倍率，无需重启游戏。"
            + "旧配置项 [Markers] IconScaleMultiplier 仍会被读取并沿用其值。";

        // Legacy upgrade aliases: the global file is authoritative first; an absent key falls back to the pre-1.5
        // BepInEx config ([Markers] OpacityMultiplier / [Markers] IconScaleMultiplier, then the Chinese key).
        float opacityDefault = MarkerVisualPolicy.DefaultOpacityMultiplier;
        if (TryReadLegacyFloat(globalConfigTextBeforeLoad, legacyConfigTextBeforeLoad, SectionMarkers, KeyOpacityMultiplier, "Markers", "OpacityMultiplier", out float parsedOpacity))
            opacityDefault = parsedOpacity;
        var opacityMultiplierSetting = ModuleConfig.Bind(
            SectionMarkers, KeyOpacityMultiplier, opacityDefault,
            new ConfigDescription(
                opacityMultiplierDescription,
                new AcceptableValueRange<float>(MarkerVisualPolicy.MinimumOpacityMultiplier, MarkerVisualPolicy.MaximumOpacityMultiplier)));

        float iconScaleDefault = MarkerVisualPolicy.DefaultIconScaleMultiplier;
        if (TryReadLegacyFloat(globalConfigTextBeforeLoad, legacyConfigTextBeforeLoad, SectionMarkers, KeyIconScaleMultiplier, "Markers", "IconScaleMultiplier", out float parsedScale))
            iconScaleDefault = parsedScale;
        var iconScaleMultiplierSetting = ModuleConfig.Bind(
            SectionMarkers, KeyIconScaleMultiplier, iconScaleDefault,
            new ConfigDescription(
                iconScaleMultiplierDescription,
                new AcceptableValueRange<float>(MarkerVisualPolicy.MinimumIconScaleMultiplier, MarkerVisualPolicy.MaximumIconScaleMultiplier)));
        MarkerVisualPolicy.Configure(opacityMultiplierSetting.Value, iconScaleMultiplierSetting.Value);

        // [诊断] 放置诊断: the single switch behind the "[DIAG] marker placement:" lines. It is deliberately
        // independent of every other log/verbose setting - off (the default) means the marker path returns before it gathers
        // anything, so a normal run writes zero of these lines and pays nothing for them.
        const string markerPlacementDescription =
            "诊断开关：开启后，每次标记放置变化写一行“[DIAG] marker placement”诊断"
            + "（标记类型与名称、跟踪节点是否为空、相机是否可用、到相机距离、容器局部缩放、近距系数、内容缩放、"
            + "轴心纵坐标与可见底边补偿、图标世界坐标、标题世界偏移）。整场最多 200 行，同一标记只在移动超过 0.5 单位或容器缩放变化"
            + "超过 0.01 后才重复，关闭时零输出、不受其它日志开关影响；仅用于定位图标与物品的贴合问题。"
            + "旧配置项 [Diagnostics] MarkerPlacement 仍会被读取并沿用其值。";
        bool placementDefault = false;
        if (TryReadLegacyBool(globalConfigTextBeforeLoad, legacyConfigTextBeforeLoad, SectionDiagnostics, KeyMarkerPlacement, "Diagnostics", "MarkerPlacement", out bool parsedPlacement))
            placementDefault = parsedPlacement;
        var markerPlacementSetting = ModuleConfig.Bind(SectionDiagnostics, KeyMarkerPlacement, placementDefault, markerPlacementDescription);
        MarkerPlacementDiagnostics.Configure(markerPlacementSetting.Value);

        // Kept for the hot reload: the poll is a static, per-frame entry point and cannot close over these.
        _iconGroup = iconGroupSetting;
        _opacityMultiplier = opacityMultiplierSetting;
        _iconScaleMultiplier = iconScaleMultiplierSetting;
        Instance = this;

        MarkersEnabled = hawModule.Active;
        if (!hawModule.Active) Logs.LogInfo("物品标记已关闭，可在模组设置中随时开启。");

        // The coordinator owns the reload policy (poll, stamp, retry, one-shot failure); everything it calls back into is
        // BepInEx/Unity code that lives here, which is what keeps the policy headless-testable.
        _configHotReload = new ConfigHotReloadCoordinator(
            () => ConfigFileStamp.Read(ConfigFilePath()),
            QueueReloadedConfig,
            (opacityMultiplier, iconScaleMultiplier) =>
                Logs.LogInfo(ConfigReloadReport.Success(opacityMultiplier, iconScaleMultiplier)),
            exception => Logs.LogError(ConfigReloadReport.Failure(exception)));

        EntryPoint.Init();

        ClassInjector.RegisterTypeInIl2Cpp<ItemMarkerHost>();
        ItemMarkerHost.Instance = AddComponent<ItemMarkerHost>();

#if ITEMMARKER_DIAG
        ClassInjector.RegisterTypeInIl2Cpp<ItemStateProbe>();
        AddComponent<ItemStateProbe>();
        Log.LogInfo("diagnostic item-state probe active (local build only)");
#endif
        Logs.LogInfo("[DIAG] startup: harmony patchall begin");
        new Harmony(PluginInfo.GUID).PatchAll(typeof(Plugin).Assembly);
        Logs.LogInfo("[DIAG] startup: harmony patchall done");

        MarkerFeature.Init();
        FeatureDriver.Attach(MarkerFeature);
        hawModule.EnabledChanged += ApplyMaster;
        if (HawSharingModule.Module != null) HawSharingModule.Module.EnabledChanged += ApplySharing;
        ApplySharing(HawSharingModule.Active);
        HawSettings.OnUnload(() =>
        {
            hawModule.EnabledChanged -= ApplyMaster;
            if (HawSharingModule.Module != null) HawSharingModule.Module.EnabledChanged -= ApplySharing;
            ApplyMaster(false);
        });

        // Live switch: both the per-entry event and a config reload re-run the icon layer / the [标记] appearance
        // multipliers and refresh the markers that are already placed. Both callbacks can run on the config-file
        // watcher thread, so they only queue the work; the host drains it on the Unity main thread.
        ModuleConfig.SettingChanged += (_, args) =>
        {
            if (args?.ChangedSetting == null)
                return;
            if (IsSetting(args.ChangedSetting.Definition, SectionIcons, KeyIconGroup))
            {
                // Only a bound entry has a value; a file without the key keeps the markers on the game's own icon.
                if (_iconGroup != null)
                    ItemMarker.RequestIconGroupReload(_iconGroup.Value);
            }
            else if (IsSetting(args.ChangedSetting.Definition, SectionMarkers, KeyOpacityMultiplier)
                || IsSetting(args.ChangedSetting.Definition, SectionMarkers, KeyIconScaleMultiplier))
                ItemMarker.RequestMarkerVisualMultipliers(opacityMultiplierSetting.Value, iconScaleMultiplierSetting.Value);
            else if (IsSetting(args.ChangedSetting.Definition, SectionDiagnostics, KeyMarkerPlacement))
                MarkerPlacementDiagnostics.Configure(markerPlacementSetting.Value);
        };
        ModuleConfig.ConfigReloaded += (_, _) =>
        {
            // Another component (the core, a config manager, another mod) re-read the file: queue and arm it, so the host's
            // next drain applies it and CompleteConfigHotReload accepts the stamp. One apply, one receipt - and the poll
            // then sees an accepted stamp and does not re-read the same change.
            _configHotReload?.OnConfigFileReloaded();
        };
        PrepareConfigHotReload();

        // Build marker, so the log alone says which build is loaded: this rc2 candidate drops the duplicate base
        // OnCustomDataUpdated hooks that overflowed the startup stack; it still carries the sprite-pivot bottom-anchor
        // fix and the optional [诊断] 放置诊断 block.
        Logs.LogInfo("[DIAG] build: 1.5.6 scan/share prep trim + paced NB visibility + stack-safe custom-data hooks + marker-side bottom anchor + placement diagnostics");
        Logs.LogInfo($"{PluginInfo.NAME} {PluginInfo.VERSION} loaded");
        Logs.LogInfo("[DIAG] startup: init complete");
    }

    /// <summary>
    /// Hands the values the config file currently holds to the mailboxes the Unity main thread drains. Runs on whichever
    /// thread raised the config event: it only queues, it never touches a Unity object. The <c>[标记]</c> pair is
    /// queued on every reload - a file that only changed 透明度倍率/图标缩放倍率 must still be applied -
    /// while the icon layer is only asked to reload when the group really changed.
    /// </summary>
    private void QueueReloadedConfig()
    {
        // The file is the authority, not the bound entry: a ConfigFile keeps an entry's value when its key disappears from
        // the file (ConfigFile.Reload only updates keys it still finds), so a key deleted while the game runs has to be read
        // from the text to make the markers fall back to the game's own icon instead of keeping the old theme.
        string configText = TryReadConfigText(ConfigFilePath());
        IconGroupConfigState iconGroupState = IconGroupConfigSource.TryRead(configText, out string configuredIconGroup);
        ConfigReloadPlan plan = ConfigReloadPlanner.For(
            iconGroupState == IconGroupConfigState.Present,
            configuredIconGroup,
            IconManager.CurrentGroup,
            IconManager.RequestedGroupConfigured,
            IconManager.RequestedGroup,
            _opacityMultiplier.Value,
            _iconScaleMultiplier.Value);
        if (plan.QueueIconGroup)
        {
            IconGroupConfigDecision decision = IconGroupConfigSource.Decide(true, iconGroupState);
            ItemMarker.RequestIconGroupReload(
                IconGroupConfigSource.ValueFor(decision, configuredIconGroup, IconGroupSelection.DefaultGroup));
        }

        ItemMarker.RequestMarkerVisualMultipliers(plan.OpacityMultiplier, plan.IconScaleMultiplier);
    }

    /// <summary>
    /// The exact text of this mod's config file, or <c>null</c> when it cannot be read. A read failure is reported as
    /// "unknown", which the icon-group decision answers with the game's own icon - never as a fresh install, because a file
    /// that exists but cannot be read must not have a default written over it.
    /// </summary>
    private static string TryReadConfigText(string path)
    {
        try
        {
            return string.IsNullOrEmpty(path) ? null : File.ReadAllText(path);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Turns config hot reload on. BepInEx.Core has no file watcher for the config file (verified against the shipped
    /// BepInEx.Core.dll), so <see cref="PollConfigReload"/> stats the file itself once per poll interval. The stamp that
    /// Load() already applied is recorded here, so the first poll does not reload what was just read.
    /// </summary>
    private void PrepareConfigHotReload()
    {
        _configHotReload.Prime();
        string path = ConfigFilePath();
        Logs.LogInfo($"[DIAG] config hot reload armed: polling '{path}' every "
            + $"{ConfigHotReloadGate.PollIntervalSeconds:0.0}s; a saved value is picked up within a poll or two.");
    }

    /// <summary>
    /// Per-frame entry point called by <see cref="ItemMarkerHost"/> (a BepInEx 6 <see cref="BasePlugin"/> has no Update of
    /// its own). The coordinator throttles the stat to <see cref="ConfigHotReloadGate.PollIntervalSeconds"/>, re-reads this
    /// mod's config file when its stamp changed and arms the apply; the host drains the values and then calls
    /// <see cref="CompleteConfigHotReload"/>. Nothing thrown here may escape into the game loop.
    /// </summary>
    internal static void PollConfigReload(float now)
    {
        Plugin plugin = Instance;
        if (plugin?._configHotReload == null)
            return;

        try
        {
            plugin._configHotReload.Poll(now, plugin.ReloadConfigFile);
        }
        catch (Exception exception)
        {
            plugin._configHotReload.ReportFailure(exception);
        }
    }

    /// <summary>
    /// The re-read itself: <c>ModuleConfig.Reload()</c> loads the file into the existing ConfigEntry instances and raises
    /// ConfigReloaded at the end. Queueing the values, catching a throw (the old stamp then stays and the next poll
    /// retries), accepting the stamp and the receipt all belong to <see cref="ConfigHotReloadCoordinator"/>.
    /// </summary>
    private void ReloadConfigFile() => ModuleConfig.Reload();

    /// <summary>
    /// Main thread, right after the host drained the queued values: the coordinator accepts the stamp of the file that was
    /// applied and writes the receipt with the values that are really in effect - the only place a stamp is accepted, so a
    /// poll, an external reload and a repeated event can never apply the same file change twice.
    /// <paramref name="applied"/> is false when the drain threw; the old stamp is then kept and the next poll applies the
    /// change again.
    /// </summary>
    internal static void CompleteConfigHotReload(bool applied)
    {
        Instance?._configHotReload?.CompleteApply(
            applied,
            MarkerVisualPolicy.OpacityMultiplier,
            MarkerVisualPolicy.IconScaleMultiplier);
    }

    /// <summary>Path of this mod's global config file; an unreadable property counts as "no file".</summary>
    private static string ConfigFilePath()
    {
        try
        {
            return ModuleConfig != null ? ModuleConfig.ConfigFilePath : _moduleConfigPath;
        }
        catch (Exception)
        {
            return _moduleConfigPath;
        }
    }

    /// <summary>Predicted path of the HawCore global config file for this module (used before registration).</summary>
    private static string ModuleConfigPath()
    {
        try
        {
            return System.IO.Path.Combine(HawSettings.Root, ModuleId + ".cfg");
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Pre-1.5 config path inside BepInEx/config; read-only upgrade source, never written by this version.</summary>
    private static string LegacyConfigFilePath()
    {
        try
        {
            return System.IO.Path.Combine(Paths.ConfigPath, PluginInfo.GUID + ".cfg");
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads a floating setting with upgrade aliases: the global file first (Chinese section/key, then the legacy
    /// English section/key), then the pre-1.5 BepInEx config (Chinese, then legacy English). Returns false when no
    /// usable value exists, so the caller keeps the shipped default.
    /// </summary>
    private static bool TryReadLegacyFloat(
        string globalText, string legacyText,
        string section, string key, string legacySection, string legacyKey, out float value)
    {
        value = 0f;
        if (!TryReadAliasText(globalText, legacyText, section, key, legacySection, legacyKey, out string raw))
            return false;
        return float.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value)
            && !float.IsNaN(value) && !float.IsInfinity(value);
    }

    private static bool TryReadLegacyBool(
        string globalText, string legacyText,
        string section, string key, string legacySection, string legacyKey, out bool value)
    {
        value = false;
        if (!TryReadAliasText(globalText, legacyText, section, key, legacySection, legacyKey, out string raw))
            return false;
        return bool.TryParse(raw, out value);
    }

    private static bool TryReadAliasText(
        string globalText, string legacyText,
        string section, string key, string legacySection, string legacyKey, out string raw)
    {
        if (globalText != null
            && (IconGroupConfigSource.TryReadEntry(globalText, section, key, out raw)
                || IconGroupConfigSource.TryReadEntry(globalText, legacySection, legacyKey, out raw)))
            return true;
        if (legacyText != null
            && (IconGroupConfigSource.TryReadEntry(legacyText, section, key, out raw)
                || IconGroupConfigSource.TryReadEntry(legacyText, legacySection, legacyKey, out raw)))
            return true;
        raw = null;
        return false;
    }

    private static bool IsSetting(ConfigDefinition definition, string section, string key)
        => string.Equals(definition.Section, section, StringComparison.OrdinalIgnoreCase)
            && string.Equals(definition.Key, key, StringComparison.OrdinalIgnoreCase);
}
