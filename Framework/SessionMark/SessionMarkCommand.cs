namespace Hikaria.ItemMarker.Framework;

/// <summary>
/// Which of the two entries a line came in on. Both share this one parser and the one executor behind it, so the accepted
/// grammar can never drift between the in-game terminal and the local chat box.
/// </summary>
public enum SessionMarkEntryPoint
{
    /// <summary>Typed into a security terminal: the command token is <c>NB</c>.</summary>
    Terminal = 0,

    /// <summary>Typed into the local chat box as <c>/NB</c>; silently consumed, never broadcast.</summary>
    Chat = 1,
}

/// <summary>Why a line that looked like the command was refused. Chat refuses silently; the terminal answers one line.</summary>
public enum SessionMarkRejection
{
    None = 0,

    /// <summary><c>-T</c> asked for an expiry: this mod's markers last exactly one expedition, so the switch is refused.</summary>
    TimeoutNotSupported = 1,

    /// <summary>An unknown dash-switch was given.</summary>
    UnknownOption = 2,

    /// <summary>More than one zone token was given.</summary>
    ZoneRepeated = 3,

    /// <summary>The zone token did not carry a positive display number.</summary>
    ZoneInvalid = 4,

    /// <summary><c>-R</c> was combined with a zone or a filter: clearing and scanning are two different commands.</summary>
    ResetWithArguments = 5,
}

/// <summary>
/// What a scan may look at. The class decides both which switch/filter selects it and whether it may be queried outside the
/// zone the command was issued in: resource packs, consumables and loose key items only exist in the origin zone, while the
/// fixed facilities this mod already marks can be asked for in an explicitly named zone.
/// </summary>
public enum SessionMarkCategory
{
    ResourcePack = 0,
    Consumable = 1,
    KeyItem = 2,
    Facility = 3,
}

/// <summary>
/// A parsed <c>NB</c> / <c>/NB</c> line. Immutable: the executor never re-reads the raw line, so a plan can be handed to
/// the shared-marker sender and to the regression suite without anything else parsing text again.
/// </summary>
public readonly struct SessionMarkPlan
{
    internal SessionMarkPlan(
        bool isValid,
        SessionMarkRejection rejection,
        SessionMarkEntryPoint entryPoint,
        bool reset,
        bool all,
        bool unfiltered,
        int explicitZoneNumber,
        string[] itemFilters,
        bool resources,
        bool consumables)
    {
        IsValid = isValid;
        Rejection = rejection;
        EntryPoint = entryPoint;
        Reset = reset;
        All = all;
        Unfiltered = unfiltered;
        ExplicitZoneNumber = explicitZoneNumber;
        ItemFilters = itemFilters ?? Array.Empty<string>();
        Resources = resources;
        Consumables = consumables;
    }

    public bool IsValid { get; }

    public SessionMarkRejection Rejection { get; }
    public SessionMarkEntryPoint EntryPoint { get; }

    /// <summary><c>-R</c>: clear this expedition's session markers only (normal discovery is never touched).</summary>
    public bool Reset { get; }

    /// <summary>
    /// Every kind of the zone the command came from, not only the filtered ones. Two lines set it: <c>-A</c>, and a line
    /// that named nothing at all (<c>NB</c> / <c>/NB</c>). The reference terminal's bare spelling was rewritten to its
    /// shipped word list (NetmapOverridePatch.cs:50-53) and therefore answered only resource packs, loose key items and
    /// terminals; this build answers the whole origin zone instead, which is what the reference's own <c>-A</c> did there.
    /// </summary>
    public bool All { get; }

    /// <summary>
    /// No filter word was given at all - neither a category word nor a free word - but a zone was named, which is the one
    /// empty-filter case the reference answered with its three switches instead of its word list: <c>NMAP E_11</c> reached
    /// <c>NetmapOverridePatch.cs:292-297</c> and therefore selected every resource pack, every loose key item and every
    /// consumable of that zone plus every device family whose branch reads that switch. It stays narrower than <see
    /// cref="All"/> (the container body and the ordinary door never read it), so a zone-only line is not the same answer
    /// as <c>-A</c>.
    /// </summary>
    public bool Unfiltered { get; }
    /// <summary>Explicit display number from a <c>ZONE_n</c> / <c>E_n</c> token; 0 means "the zone the command came from".</summary>
    public int ExplicitZoneNumber { get; }

    /// <summary>Free-form key/name words, upper-cased, matched as "contains" like the reference terminal did.</summary>
    public string[] ItemFilters { get; }

    public bool Resources { get; }

    public bool Consumables { get; }

    /// <summary>The command token of an entry point, without the chat slash.</summary>
    public static string Token(SessionMarkEntryPoint entryPoint) => entryPoint == SessionMarkEntryPoint.Chat ? "/NB" : "NB";

    /// <summary>
    /// True when <paramref name="line"/>'s first token is exactly this entry's command token. A plain message, <c>NBC</c>,
    /// <c>/NBX</c>, another terminal command (<c>NMAP</c>, <c>PING</c>…) or somebody else's chat text never matches, because
    /// the whole token is compared and nothing else is inspected.
    /// </summary>
    public static bool IsCommandLine(string line, SessionMarkEntryPoint entryPoint)
        => SessionMarkCommand.TrySplitFirstToken(line, out string token, out _)
            && string.Equals(token, Token(entryPoint), StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The one parser both entries use. Grammar (the reference terminal's, minus the expiry it used to accept):
/// <code>
/// NB [-A] [-P] [-R] [FILTERS…] [ZONE_n]
/// </code>
/// <c>-P</c> is accepted and does nothing (permanent markers no longer exist: every session marker lasts exactly this
/// expedition). <c>-T</c> is explicitly refused. Filters are <c>RES</c>/<c>CON</c> category words, any prefix of
/// "RESOURCES"/"CONSUMABLES" of at least three characters, or a plain word matched against item keys and names.
/// A line with no argument at all is <c>-A</c> in the zone it was issued in - see <see cref="SessionMarkPlan.All"/> - and
/// an explicit filter is always applied to that same origin zone, whether or not the line also named one.
public static class SessionMarkCommand
{
    private const string ResourcesWord = "RESOURCES";
    private const string ConsumablesWord = "CONSUMABLES";
    private const int CategoryWordMinimumLength = 3;

    /// <summary>
    /// Parses <paramref name="line"/>. <paramref name="plan"/> is always written (a refused plan carries its reason) and the
    /// return value says whether it may be executed.
    /// </summary>
    public static bool TryParse(string line, SessionMarkEntryPoint entryPoint, out SessionMarkPlan plan)
    {
        plan = Refused(entryPoint, SessionMarkRejection.None);
        if (!SessionMarkPlan.IsCommandLine(line, entryPoint))
            return false;

        string[] tokens = SplitTokens(line, entryPoint);
        bool reset = false;
        bool all = false;
        int zoneNumber = 0;
        bool zoneSeen = false;
        bool resources = false;
        bool consumables = false;
        var filters = new List<string>();

        for (int index = 0; index < tokens.Length; index++)
        {
            string token = tokens[index];
            if (token.Length == 0)
                continue;

            if (token[0] == '-')
            {
                if (string.Equals(token, "-A", StringComparison.OrdinalIgnoreCase))
                {
                    all = true;
                }
                else if (string.Equals(token, "-P", StringComparison.OrdinalIgnoreCase))
                {
                    // Compatibility only: the reference's permanent markers are gone, this mod's markers are per expedition.
                }
                else if (string.Equals(token, "-R", StringComparison.OrdinalIgnoreCase))
                {
                    reset = true;
                }
                else if (string.Equals(token, "-T", StringComparison.OrdinalIgnoreCase))
                {
                    plan = Refused(entryPoint, SessionMarkRejection.TimeoutNotSupported);
                    return false;
                }
                else
                {
                    plan = Refused(entryPoint, SessionMarkRejection.UnknownOption);
                    return false;
                }

                continue;
            }

            if (TryReadZoneNumber(token, out int number))
            {
                if (number <= 0)
                {
                    plan = Refused(entryPoint, SessionMarkRejection.ZoneInvalid);
                    return false;
                }

                if (zoneSeen)
                {
                    plan = Refused(entryPoint, SessionMarkRejection.ZoneRepeated);
                    return false;
                }

                zoneSeen = true;
                zoneNumber = number;
                continue;
            }

            if (LooksLikeZoneToken(token))
            {
                // A token that starts like a zone but does not carry a positive number is a typo, never a filter word.
                plan = Refused(entryPoint, SessionMarkRejection.ZoneInvalid);
                return false;
            }

            if (token.Length >= CategoryWordMinimumLength && StartsWithWord(ResourcesWord, token))
            {
                resources = true;
                continue;
            }

            if (token.Length >= CategoryWordMinimumLength && StartsWithWord(ConsumablesWord, token))
            {
                consumables = true;
                continue;
            }

            filters.Add(token.ToUpperInvariant());
        }

        // -R clears and nothing else. A line that also names a zone or a filter is refused instead of quietly clearing
        // something the player did not describe: "-R ZONE_5" reads like a zone-scoped reset this command cannot honour.
        if (reset)
        {
            if (zoneSeen || all || resources || consumables || filters.Count > 0)
            {
                plan = Refused(entryPoint, SessionMarkRejection.ResetWithArguments);
                return false;
            }

            plan = new SessionMarkPlan(true, SessionMarkRejection.None, entryPoint, true, false, false, 0,
                Array.Empty<string>(), false, false);
            return true;
        }

        // A line that named neither a switch nor a word is the reference terminal's "no filter at all" case, and this
        // build answers it with everything that terminal could put a marker on in the zone the line was issued in, which
        // is exactly what its own -A selected there. The reference rewrote a bare NMAP to its shipped word list
        // (NetmapOverridePatch.cs:50-53) and therefore reached only the resource packs, the loose key items and the
        // terminals; that rewrite is deliberately not repeated - the accepted behaviour is "a bare NB is -A in this
        // zone".
        //   * nothing at all, not even a zone  -> the whole origin zone, exactly like -A there;
        //   * a zone and nothing else (NMAP E_11) -> the reference's empty-filter switch set, which stays one family
        //     narrower than -A (it never reached the container body or the ordinary door).
        // The zone still bounds the answer: without a zone token the command scans the zone it came from, never the level.
        bool unfiltered = filters.Count == 0 && !all && !resources && !consumables;
        bool bare = unfiltered && !zoneSeen;
        plan = new SessionMarkPlan(true, SessionMarkRejection.None, entryPoint, false, all || bare,
            unfiltered && zoneSeen, zoneNumber, filters.ToArray(), resources, consumables);
        return true;
    }

    private static SessionMarkPlan Refused(SessionMarkEntryPoint entryPoint, SessionMarkRejection rejection)
        => new(false, rejection, entryPoint, false, false, false, 0, Array.Empty<string>(), false, false);

    /// <summary>
    /// Reads a <c>ZONE_n</c> or <c>E_n</c> token. The whole token is compared, so <c>ZONE_1</c> can never be read as part
    /// of <c>ZONE_10</c> and vice versa; digits only, no sign, no decimals.
    /// </summary>
    internal static bool TryReadZoneNumber(string token, out int number)
    {
        number = 0;
        string digits;
        if (token.StartsWith("ZONE_", StringComparison.OrdinalIgnoreCase))
            digits = token.Substring(5);
        else if (token.StartsWith("E_", StringComparison.OrdinalIgnoreCase))
            digits = token.Substring(2);
        else
            return false;

        if (digits.Length == 0)
            return false;

        for (int index = 0; index < digits.Length; index++)
        {
            if (digits[index] < '0' || digits[index] > '9')
                return false;
        }

        return int.TryParse(digits, out number);
    }

    private static bool LooksLikeZoneToken(string token)
        => token.StartsWith("ZONE_", StringComparison.OrdinalIgnoreCase)
            || token.StartsWith("E_", StringComparison.OrdinalIgnoreCase);

    private static bool StartsWithWord(string word, string token)
        => word.StartsWith(token, StringComparison.OrdinalIgnoreCase);

    private static string[] SplitTokens(string line, SessionMarkEntryPoint entryPoint)
    {
        if (string.IsNullOrWhiteSpace(line))
            return Array.Empty<string>();

        string trimmed = line.Trim();
        // The command token itself is dropped: a chat line carries a leading slash, so the separator is the same.
        int separator = trimmed.IndexOf(' ');
        int tab = trimmed.IndexOf('\t');
        if (tab >= 0 && (separator < 0 || tab < separator))
            separator = tab;

        if (separator < 0)
            return Array.Empty<string>();

        return trimmed.Substring(separator + 1)
            .Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
    }

    internal static bool TrySplitFirstToken(string line, out string token, out string rest)
    {
        token = null;
        rest = null;
        if (string.IsNullOrWhiteSpace(line))
            return false;

        string trimmed = line.TrimStart();
        int end = trimmed.IndexOfAny(new[] { ' ', '\t' });
        if (end < 0)
        {
            token = trimmed;
            rest = string.Empty;
            return token.Length > 0;
        }

        token = trimmed.Substring(0, end);
        rest = trimmed.Substring(end + 1);
        return token.Length > 0;
    }
}
