namespace Hikaria.ItemMarker.Framework;

/// <summary>
/// The whole output contract of the session command, in one place so it can be asserted without a game:
/// <list type="bullet">
/// <item>the local chat <c>/NB</c> entry answers nothing at all - no hit count, no confirmation, and no chat line is
/// broadcast;</item>
/// <item>a teammate that receives a shared scan answers nothing at all;</item>
/// <item>the terminal answers exactly one line, and that line is only the number of instances actually marked; a refused
/// line answers one short usage line and nothing else;</item>
/// <item>no path ever emits one line per item: there is no item list, no name and no resource text in any of these
/// strings.</item>
/// </list>
/// </summary>
public static class SessionMarkOutput
{
    /// <summary>Usage shown once for a refused terminal line. It names switches only, never an item.</summary>
    public const string Usage = "NB [-A] [-P] [-R] [FILTERS] [ZONE_n]";

    /// <summary>The one usage line a refused terminal line gets, with the reason in front of it.</summary>
    public static string RejectionLine(SessionMarkRejection rejection)
    {
        switch (rejection)
        {
            case SessionMarkRejection.TimeoutNotSupported:
                return "NB: -T is not supported; session markers last this expedition only. Usage: " + Usage;
            case SessionMarkRejection.UnknownOption:
                return "NB: unknown option. Usage: " + Usage;
            case SessionMarkRejection.ZoneRepeated:
                return "NB: only one zone may be named. Usage: " + Usage;
            case SessionMarkRejection.ZoneInvalid:
                return "NB: ZONE_n must be a positive number. Usage: " + Usage;
            case SessionMarkRejection.ResetWithArguments:
                return "NB: -R clears and takes no other argument. Usage: " + Usage;
            default:
                return "NB: usage: " + Usage;
        }
    }

    /// <summary>
    /// What the entry point writes after a scan or a reset. Chat returns null - it never speaks. Terminal returns exactly one
    /// line holding the real hit count and nothing else about the items.
    /// </summary>
    public static string Result(SessionMarkEntryPoint entryPoint, int hitCount)
        => entryPoint == SessionMarkEntryPoint.Terminal ? "NB: " + (hitCount < 0 ? 0 : hitCount) + " marked" : null;

    /// <summary>
    /// What the entry point writes when the line was refused or the zone could not be resolved. Same rule as
    /// <see cref="Result"/>: chat silent, terminal one line.
    /// </summary>
    public static string Rejection(SessionMarkEntryPoint entryPoint, SessionMarkRejection rejection)
        => entryPoint == SessionMarkEntryPoint.Terminal ? RejectionLine(rejection) : null;

    /// <summary>
    /// What an entry point writes when the command itself failed (a dead handle, a scan that threw). Exactly one line and
    /// nothing else: no exception text, no item text, no stack - the detail goes to the log, once per session. Chat keeps
    /// its silence.
    /// </summary>
    public static string Failure(SessionMarkEntryPoint entryPoint)
        => entryPoint == SessionMarkEntryPoint.Terminal
            ? "NB: the command could not be completed; nothing was marked"
            : null;

    /// <summary>The zone could not be resolved to exactly one live zone. Chat silent, terminal one line.</summary>
    public static string ZoneUnresolved(SessionMarkEntryPoint entryPoint, SessionMarkZoneStatus status)
    {
        if (entryPoint != SessionMarkEntryPoint.Terminal)
            return null;

        return status == SessionMarkZoneStatus.Ambiguous
            ? "NB: that zone number is ambiguous in this level; it was not scanned"
            : "NB: no zone of this level carries that number";
    }

    /// <summary>A teammate's shared scan never produces any text anywhere: not a chat line, not a terminal line, no HUD.</summary>
    public static string RemoteResult(int appliedCount) => null;

    /// <summary>
    /// Number of output lines an entry point produces for one execution. Exists so the regression suite can prove the
    /// "local chat and remote are silent, the terminal is one summary line" rule as a count instead of a string search.
    /// </summary>
    public static int OutputLineCount(SessionMarkEntryPoint entryPoint, string text)
        => text == null || entryPoint != SessionMarkEntryPoint.Terminal ? 0 : 1;
}
