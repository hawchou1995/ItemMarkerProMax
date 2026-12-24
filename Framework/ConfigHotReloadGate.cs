using System;
using System.Globalization;
using System.IO;

namespace Hikaria.ItemMarker.Framework;

/// <summary>
/// Last-write stamp of this plugin's own config file: whether it is there, how many bytes it has and the UTC
/// last-write ticks.
/// </summary>
/// <remarks>
/// BepInEx.Core ships no file watcher for config files (checked against the shipped <c>BepInEx.Core.dll</c>: no
/// <c>FileSystemWatcher</c> is used for configs), so the plugin stats its own file instead of watching it. Reading the
/// stamp never throws: a locked or missing file counts as "not there", which the gate below treats as "no change", so a
/// file that cannot be read costs nothing and never spams the log.
/// Deliberately free of UnityEngine and BepInEx types so the headless verification project can link and exercise it.
/// </remarks>
public readonly struct ConfigFileStamp
{
    public ConfigFileStamp(bool exists, long length, long writeTicks)
    {
        Exists = exists;
        Length = length;
        WriteTicks = writeTicks;
    }

    /// <summary>False for "no file" and for "the stamp could not be read"; both mean the values in effect stay.</summary>
    public bool Exists { get; }

    /// <summary>File size in bytes; part of the stamp because a same-second save only changes the length sometimes.</summary>
    public long Length { get; }

    /// <summary><see cref="DateTime.Ticks"/> of <c>LastWriteTimeUtc</c>; the second half of the stamp.</summary>
    public long WriteTicks { get; }

    /// <summary>Stats <paramref name="path"/>; a missing path, an empty path or any IO error yields the default stamp.</summary>
    public static ConfigFileStamp Read(string path)
    {
        try
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return default;

            var info = new FileInfo(path);
            return new ConfigFileStamp(true, info.Length, info.LastWriteTimeUtc.Ticks);
        }
        catch (Exception)
        {
            return default;
        }
    }

    public override string ToString()
        => Exists
            ? string.Format(CultureInfo.InvariantCulture, "exists length={0} ticks={1}", Length, WriteTicks)
            : "missing";
}

/// <summary>
/// Poll and retry policy for the config hot reload. The plugin stats its own config file through this gate every
/// <see cref="PollIntervalSeconds"/>: it answers "is it time to look" and "did the file change", and it only accepts a
/// stamp once the reload that read it was applied. A failed reload therefore keeps the old stamp and is retried on the
/// next poll instead of being skipped, and a reload that succeeded cannot fire twice for the same file content. The
/// failure report is one-shot per failure episode, so a file that keeps failing logs one line and stays retried.
/// Deliberately free of UnityEngine and BepInEx types so the headless verification project can link and exercise it.
/// </summary>
public sealed class ConfigHotReloadGate
{
    /// <summary>How often the config file is stat'ed. The file itself is only read when the stamp changed.</summary>
    public const float PollIntervalSeconds = 0.5f;

    private bool _hasAcceptedStamp;
    private long _length;
    private long _writeTicks;
    private float _nextPollAt = float.NegativeInfinity;
    private bool _failureReported;

    /// <summary>True when a stamp was accepted, i.e. <see cref="ShouldReload"/> can answer "unchanged".</summary>
    public bool HasAcceptedStamp => _hasAcceptedStamp;

    /// <summary>The stamp that was applied last; only meaningful while <see cref="HasAcceptedStamp"/> is true.</summary>
    public ConfigFileStamp AcceptedStamp => new(_hasAcceptedStamp, _length, _writeTicks);

    /// <summary>Records the stamp Load() already applied, so the first poll does not reload what was just read.</summary>
    public void Prime(ConfigFileStamp stamp) => Accept(stamp);

    /// <summary>True once per <see cref="PollIntervalSeconds"/>; the caller then stats the file and asks below.</summary>
    public bool IsPollDue(float now)
    {
        if (now < _nextPollAt)
            return false;

        _nextPollAt = now + PollIntervalSeconds;
        return true;
    }

    /// <summary>
    /// True when the file has to be re-read: its size or its last write changed, or no stamp was accepted yet. A missing
    /// file is never a change - the values in effect stay.
    /// </summary>
    public bool ShouldReload(ConfigFileStamp stamp)
    {
        if (!stamp.Exists)
            return false;

        if (!_hasAcceptedStamp)
            return true;

        return stamp.Length != _length || stamp.WriteTicks != _writeTicks;
    }

    /// <summary>The reload was applied: accept its stamp and re-arm the one-shot failure report.</summary>
    public void OnReloadSucceeded(ConfigFileStamp stamp)
    {
        Accept(stamp);
        _failureReported = false;
    }

    /// <summary>True only for the first failure in a row, so a broken file logs once and still retries.</summary>
    public bool OnReloadFailed()
    {
        if (_failureReported)
            return false;

        _failureReported = true;
        return true;
    }

    private void Accept(ConfigFileStamp stamp)
    {
        _hasAcceptedStamp = stamp.Exists;
        _length = stamp.Length;
        _writeTicks = stamp.WriteTicks;
    }
}

/// <summary>
/// The two log lines of the config hot reload, kept here so the exact wording the verification protocol greps for exists
/// in one place (and can be asserted headless). Both are written straight to the log source, never through a verbose
/// switch: a reload that happened must be observable.
/// </summary>
public static class ConfigReloadReport
{
    /// <summary>Receipt of an applied reload; carries the two values that are really in effect (after sanitising).</summary>
    public const string SuccessPrefix = "[DIAG] config reloaded:";

    /// <summary>Prefix of the one-shot failure line; the next poll retries, so the values in effect stay.</summary>
    public const string FailurePrefix = "config reload failed; the values already in effect stay and the next poll retries: ";

    /// <summary>One receipt line, with the effective (already clamped) multipliers.</summary>
    public static string Success(float opacityMultiplier, float iconScaleMultiplier)
        => string.Format(
            CultureInfo.InvariantCulture,
            "{0} opacity={1:0.###} iconScale={2:0.###}",
            SuccessPrefix,
            opacityMultiplier,
            iconScaleMultiplier);

    /// <summary>The failure line; <paramref name="exception"/> may be null, the line is still unambiguous.</summary>
    public static string Failure(Exception exception)
        => FailurePrefix + (exception?.ToString() ?? "<no exception>");
}
