using System;

namespace Hikaria.ItemMarker.Framework;

/// <summary>
/// What one config-file reload has to hand over: the <c>[Markers]</c> pair always, the icon group only when it really
/// changed.
/// </summary>
public readonly struct ConfigReloadPlan
{
    public ConfigReloadPlan(bool queueIconGroup, float opacityMultiplier, float iconScaleMultiplier)
    {
        QueueIconGroup = queueIconGroup;
        OpacityMultiplier = opacityMultiplier;
        IconScaleMultiplier = iconScaleMultiplier;
    }

    /// <summary>True only when the configured icon group differs from the one that is loaded right now.</summary>
    public bool QueueIconGroup { get; }

    /// <summary>Opacity multiplier as the file holds it; carried on every reload, whatever the icon group does.</summary>
    public float OpacityMultiplier { get; }

    /// <summary>Icon-size multiplier as the file holds it; carried on every reload.</summary>
    public float IconScaleMultiplier { get; }
}

/// <summary>
/// Decides what a reload queues. The <c>[Markers]</c> pair is part of every plan - a file that only changed
/// <c>OpacityMultiplier</c> / <c>IconScaleMultiplier</c> must still reach the apply path - while the icon layer is only
/// asked to reload when the configured group is not the loaded one (re-creating every sprite for an opacity edit would be
/// wasted work).
/// Deliberately free of UnityEngine and BepInEx types so the headless verification project can link and exercise it.
/// </summary>
public static class ConfigReloadPlanner
{
    public static ConfigReloadPlan For(
        string configuredIconGroup,
        string loadedIconGroup,
        float opacityMultiplier,
        float iconScaleMultiplier)
        => For(configuredIconGroup, loadedIconGroup, null, opacityMultiplier, iconScaleMultiplier);

    /// <summary>
    /// The plan with the value of the last load: <paramref name="requestedIconGroup"/> is what the loader was last
    /// started with. It is what keeps a group that is <em>not</em> installed from being applied again on every file
    /// change - that value already produced the current state (nothing loaded, every marker on the game's own icon), so
    /// re-creating the sprites for it would only repeat the warning.
    /// </summary>
    public static ConfigReloadPlan For(
        string configuredIconGroup,
        string loadedIconGroup,
        string requestedIconGroup,
        float opacityMultiplier,
        float iconScaleMultiplier)
        => new(NeedsIconReload(configuredIconGroup, loadedIconGroup, requestedIconGroup), opacityMultiplier, iconScaleMultiplier);

    /// <summary>
    /// Whether the configured group still has to be loaded. False when the loaded group already answers the
    /// configuration, and false when this exact value was already applied - a request that could not load a group is not
    /// repeated by unrelated config changes. IconManager polls a missing folder separately.
    /// </summary>
    public static bool NeedsIconReload(string configuredIconGroup, string loadedIconGroup, string requestedIconGroup)
        => NeedsIconReload(true, configuredIconGroup, loadedIconGroup, true, requestedIconGroup);

    /// <summary>
    /// The same question with the presence of the key: a config file may simply carry no <c>[Icons] IconGroup</c> line, and
    /// "no key" is a state of its own - neither an empty value (the icon-root mode) nor the default group. While no key is
    /// configured, whatever is loaded has to be dropped once (the markers keep the game's own icon); once nothing is loaded
    /// and nothing was requested, that state is stable and is not repeated on every file change. A key that appears later is
    /// applied exactly once.
    /// </summary>
    public static bool NeedsIconReload(
        bool configuredIconGroupPresent,
        string configuredIconGroup,
        string loadedIconGroup,
        bool requestedIconGroupPresent,
        string requestedIconGroup)
    {
        if (!configuredIconGroupPresent)
            return requestedIconGroupPresent || loadedIconGroup != null;

        if (!requestedIconGroupPresent)
            return true;

        if (GroupsMatch(configuredIconGroup, loadedIconGroup))
            return false;

        return !GroupsMatch(configuredIconGroup, requestedIconGroup);
    }

    /// <summary>The plan for one reload, with the presence of the icon-group key (see the overload above).</summary>
    public static ConfigReloadPlan For(
        bool configuredIconGroupPresent,
        string configuredIconGroup,
        string loadedIconGroup,
        bool requestedIconGroupPresent,
        string requestedIconGroup,
        float opacityMultiplier,
        float iconScaleMultiplier)
        => new(
            NeedsIconReload(configuredIconGroupPresent, configuredIconGroup, loadedIconGroup, requestedIconGroupPresent, requestedIconGroup),
            opacityMultiplier,
            iconScaleMultiplier);

    /// <summary>Case-insensitive group compare; two empty values (root-directory mode) count as a match.</summary>
    public static bool GroupsMatch(string configuredIconGroup, string loadedIconGroup)
        => string.Equals(configuredIconGroup, loadedIconGroup, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Drives the config-file hot reload: one place decides when the file is re-read, one place applies (the host's existing
/// mailboxes), and one place accepts the stamp - which is what keeps a single file change applied and reported exactly
/// once, no matter whether the poll or an external <c>ConfigFile.Reload()</c> (the core, a config manager, another mod)
/// started it.
/// </summary>
/// <remarks>
/// The three steps are deliberately split by thread:
/// <list type="number">
/// <item><see cref="Poll"/> (main thread, every frame): throttles to <see cref="ConfigHotReloadGate.PollIntervalSeconds"/>,
/// stats the file, calls <c>Config.Reload()</c> when the stamp changed, then queues the values and arms the apply.</item>
/// <item>The host drains the queued values on the main thread and reports whether that worked.</item>
/// <item><see cref="CompleteApply"/> (main thread, right after the drain): accepts the stamp of the file that was just
/// applied and writes the receipt with the values that are really in effect.</item>
/// </list>
/// <see cref="OnConfigFileReloaded"/> enters at step 1's tail - queue and arm - so an externally triggered reload goes
/// through the same "apply, then accept, then report" path and the next poll does not re-read the same file. The stamp is
/// only ever accepted after a successful apply: a reload or apply failure keeps the old stamp, so the next poll retries,
/// and the failure line is reported once per failure episode (see <see cref="ConfigHotReloadGate"/>).
/// Deliberately free of UnityEngine and BepInEx types so the headless verification project can link and exercise it.
/// </remarks>
public sealed class ConfigHotReloadCoordinator
{
    private readonly ConfigHotReloadGate _gate = new();
    private readonly Func<ConfigFileStamp> _readStamp;
    private readonly Action _queueValues;
    private readonly Action<float, float> _reportReloaded;
    private readonly Action<Exception> _reportFailure;

    // Written from whichever thread raised ConfigFile.ConfigReloaded, read by the main-thread poll: volatile is enough
    // because the queued values themselves travel through the existing locked mailboxes.
    private volatile bool _applyPending;

    public ConfigHotReloadCoordinator(
        Func<ConfigFileStamp> readStamp,
        Action queueValues,
        Action<float, float> reportReloaded,
        Action<Exception> reportFailure)
    {
        _readStamp = readStamp;
        _queueValues = queueValues;
        _reportReloaded = reportReloaded;
        _reportFailure = reportFailure;
    }

    /// <summary>True while a reload's values are queued but not applied yet; the poll stays out of the way then.</summary>
    public bool IsApplyPending => _applyPending;

    /// <summary>The poll/stamp policy; exposed so the verification project can exercise it directly.</summary>
    public ConfigHotReloadGate Gate => _gate;

    /// <summary>Records the stamp <c>Load()</c> already applied, so the first poll does not reload what was just read.</summary>
    public void Prime() => _gate.Prime(ReadStamp());

    /// <summary>
    /// One poll: at most once per interval, stat the file and - when the stamp changed - call <paramref name="reload"/>
    /// (<c>Config.Reload()</c>), queue the new values and arm the apply. Returns true when the caller now has to drain and
    /// then call <see cref="CompleteApply"/>. Never touches the stamp: a reload that throws keeps the old stamp, so the
    /// next poll retries the same change.
    /// </summary>
    public bool Poll(float now, Action reload)
    {
        // A reload is already queued and waiting for the main-thread drain: it will be applied and accepted by
        // CompleteApply, so a second Reload() here would apply the same file change twice.
        if (_applyPending)
            return false;

        if (!_gate.IsPollDue(now))
            return false;

        if (!_gate.ShouldReload(ReadStamp()))
            return false;

        try
        {
            reload?.Invoke();
        }
        catch (Exception exception)
        {
            ReportFailure(exception);
            return false;
        }

        QueueAndArm();
        return true;
    }

    /// <summary>
    /// ConfigFile.ConfigReloaded fired: another component re-read the file. Only queue and arm - the values cannot be
    /// applied from here (the event may arrive on any thread) - and the host's next drain plus <see cref="CompleteApply"/>
    /// apply them and accept the stamp, so the poll does not repeat the same change.
    /// </summary>
    public void OnConfigFileReloaded() => QueueAndArm();

    /// <summary>
    /// Main thread, immediately after the queued values were drained: accepts the stamp of the file that is on disk now
    /// and writes exactly one receipt with the values that are really in effect. <paramref name="applied"/> is false when
    /// the drain threw - the old stamp is then kept, so the next poll queues and applies the change again.
    /// Returns true when a receipt was written.
    /// </summary>
    public bool CompleteApply(bool applied, float opacityMultiplier, float iconScaleMultiplier)
    {
        if (!_applyPending)
            return false;

        _applyPending = false;
        if (!applied)
            return false;

        // The single place that accepts a stamp: only here, and only after the values reached the policy and the markers.
        _gate.OnReloadSucceeded(ReadStamp());
        _reportReloaded?.Invoke(opacityMultiplier, iconScaleMultiplier);
        return true;
    }

    /// <summary>Applies the one-shot failure policy: false when this failure episode was already reported.</summary>
    public bool ReportFailure(Exception exception)
    {
        if (!_gate.OnReloadFailed())
            return false;

        _reportFailure?.Invoke(exception);
        return true;
    }

    private void QueueAndArm()
    {
        _queueValues?.Invoke();
        _applyPending = true;
    }

    private ConfigFileStamp ReadStamp()
    {
        try
        {
            return _readStamp?.Invoke() ?? default;
        }
        catch (Exception)
        {
            return default;
        }
    }
}
