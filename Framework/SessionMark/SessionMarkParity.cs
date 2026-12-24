namespace Hikaria.ItemMarker.Framework;

/// <summary>
/// The kinds of instance the reference terminal (<c>NMAP</c>) could put a navigation marker on. The names follow the nine
/// registries that terminal built when the level factory was done (Netmap.cs:105-188): two <c>ItemInLevel</c> groups
/// (resource packs and loose key items) plus the three pickup components, and the seven stationary device types.
/// <para>
/// The enum exists because the reference treated the groups differently in three ways, and a fix that keeps parity has to
/// keep them apart instead of collapsing everything into <see cref="SessionMarkCategory"/>:
/// <list type="bullet">
/// <item>which groups may only be scanned in the zone the command came from (the items, gated by <c>flag4</c>) and which
/// ones may be answered for another zone (every device, compared through <c>FloorItemLocation</c>);</item>
/// <item>which groups a line with no filter words opts in by itself - the three item categories and the families whose
/// branch reads <c>flag</c> (<see cref="SessionMarkParity.SelectedByEmptyFilterList"/>);</item>
/// <item>which groups could still be marked when this machine cannot prove a cross-machine identity (all of them: identity
/// was never a display gate there).</item>
/// </list>
/// </para>
/// </summary>
public enum SessionMarkTargetKind : byte
{
    /// <summary>A resource pack: ammo, medical, tool refill, disinfectant (<c>TerminalItemKey</c> contains <c>PACK</c>).</summary>
    ResourcePack = 0,

    /// <summary>A loose key item: keycard, cell, objective item, data cube, … (<c>TerminalItemKey</c> prefix group).</summary>
    KeyItem = 1,

    /// <summary>A consumable pickup (<c>ConsumablePickup_Core</c>): a throwable, a glow stick, a fog repeller, …</summary>
    Consumable = 2,

    /// <summary>A <c>LG_ComputerTerminal</c>.</summary>
    Terminal = 3,

    /// <summary>A <c>LG_HSU</c> (hydrostasis unit).</summary>
    HydrostasisUnit = 4,

    /// <summary>A <c>LG_BulkheadDoorController_Core</c>.</summary>
    BulkheadController = 5,

    /// <summary>A <c>LG_PowerGenerator_Core</c>.</summary>
    PowerGenerator = 6,

    /// <summary>A <c>LG_ResourceContainer_Storage</c> box body.</summary>
    ResourceContainer = 7,

    /// <summary>An ordinary <c>LG_WeakDoor</c>.</summary>
    WeakDoor = 8,

    /// <summary>An <c>LG_SecurityDoor</c>.</summary>
    SecurityDoor = 9,
}

/// <summary>
/// The three per-instance decisions of the reference terminal, kept free of game types so the regression suite can assert
/// them by executing them instead of by reading the scanner.
/// The per-kind selection table is the mapping the scanner used before this build through <see cref="SessionMarkFilters"/>,
/// spelled out per kind so the groups can no longer be silently conflated. Two lines are answered wider than the reference's
/// shipped word list ever was: a line with no argument at all (<c>NB</c> / <c>/NB</c>) is <c>-A</c> in the zone it was issued
/// in, and a line that named nothing but a zone (<c>NMAP E_11</c>) is the reference's own empty-filter switch set. Two
/// further rules are what close the reported gap: an instance the reference could select is still marked when this machine
/// cannot prove its cross-machine identity (<see cref="KeepsLocalMark"/>), and its zone is proven by the same two proofs the
/// reference used - the course node of the instance or the <c>FloorItemLocation</c> text it carries
/// (<see cref="AcceptsPlacement"/> / <see cref="FloorLocationNamesZone"/>).
/// </para>
/// </summary>
public static class SessionMarkParity
{
    /// <summary>
    /// The item groups the reference only ever scanned in the zone the command was issued in (<c>flag4</c>,
    /// NetmapOverridePatch.cs:298/311/368/404). Every stationary device could be answered for another zone, because the
    /// reference compared its <c>FloorItemLocation</c> text instead.
    /// </summary>
    public static bool IsOriginZoneOnly(SessionMarkTargetKind kind)
        => kind == SessionMarkTargetKind.ResourcePack
            || kind == SessionMarkTargetKind.KeyItem
            || kind == SessionMarkTargetKind.Consumable;

    /// <summary>The stationary device groups, i.e. everything a scan may answer for an explicitly named other zone.</summary>
    public static bool IsFacility(SessionMarkTargetKind kind) => !IsOriginZoneOnly(kind);


    /// <summary>
    /// The device family one of this mod's facility markers stands for, or false for a marker that is not one of the
    /// reference's device registries. The reference enumerated exactly seven device types (Netmap.cs:105-188); this mod
    /// also hosts markers for instances the reference never marked - the disinfection station and the HSU activator - and
    /// answering one of those as a terminal would report a terminal that is not there, count it in the terminal's number
    /// and let it travel as one. A type this table does not name is therefore not a session target at all; there is no
    /// fallback family.
    /// <para>
    /// The three kinds this build added answer with their own fixed kind first (<see cref="SessionMarkFacilityKind"/>),
    /// exactly like their text is identified: the same constant on every machine, never a live title.
    /// </para>
    /// </summary>
    public static bool TryFacilityKindFor(string markerTypeName, string facilityKind, out SessionMarkTargetKind kind)
    {
        kind = SessionMarkTargetKind.Terminal;

        if (facilityKind == SessionMarkFacilityKind.Container)
        {
            kind = SessionMarkTargetKind.ResourceContainer;
            return true;
        }

        if (facilityKind == SessionMarkFacilityKind.WeakDoor)
        {
            kind = SessionMarkTargetKind.WeakDoor;
            return true;
        }

        if (facilityKind == SessionMarkFacilityKind.SecurityDoor)
        {
            kind = SessionMarkTargetKind.SecurityDoor;
            return true;
        }

        switch (markerTypeName)
        {
            case SessionMarkFacilityTypes.ComputerTerminal:
                kind = SessionMarkTargetKind.Terminal;
                return true;
            case SessionMarkFacilityTypes.HydrostasisUnit:
                kind = SessionMarkTargetKind.HydrostasisUnit;
                return true;
            case SessionMarkFacilityTypes.BulkheadDoorController:
                kind = SessionMarkTargetKind.BulkheadController;
                return true;
            case SessionMarkFacilityTypes.PowerGenerator:
                kind = SessionMarkTargetKind.PowerGenerator;
                return true;
            case SessionMarkFacilityTypes.SecurityDoorLocks:
            case SessionMarkFacilityTypes.SecurityDoor:
                kind = SessionMarkTargetKind.SecurityDoor;
                return true;
            default:
                // A marker of a family the reference never marked (disinfection station, HSU activator) or a type this
                // build does not know: ignored instead of being answered as a terminal.
                kind = SessionMarkTargetKind.Terminal;
                return false;
        }
    }
    /// <summary>The category the parser and the plan know; the fine-grained kind only exists for the parity rules.</summary>
    public static SessionMarkCategory CategoryOf(SessionMarkTargetKind kind)
    {
        switch (kind)
        {
            case SessionMarkTargetKind.ResourcePack:
                return SessionMarkCategory.ResourcePack;
            case SessionMarkTargetKind.KeyItem:
                return SessionMarkCategory.KeyItem;
            case SessionMarkTargetKind.Consumable:
                return SessionMarkCategory.Consumable;
            default:
                return SessionMarkCategory.Facility;
        }
    }

    /// <summary>
    /// The groups the reference's own "the line named no filter words" switches opted in: its <c>flag</c>, <c>flag2</c> and
    /// <c>flag3</c>, all three set by NetmapOverridePatch.cs:292-297 when the filter list came out empty. They cover the
    /// three item categories and the device families whose branch reads <c>flag</c>. The container (NetmapOverridePatch.cs:616)
    /// and the weak door (:648) are deliberately absent: their branches do not read it, so the reference never marked them
    /// without an explicit word.
    /// </summary>
    public static bool SelectedByEmptyFilterList(SessionMarkTargetKind kind)
        => kind == SessionMarkTargetKind.ResourcePack
            || kind == SessionMarkTargetKind.KeyItem
            || kind == SessionMarkTargetKind.Consumable
            || kind == SessionMarkTargetKind.Terminal
            || kind == SessionMarkTargetKind.HydrostasisUnit
            || kind == SessionMarkTargetKind.BulkheadController
            || kind == SessionMarkTargetKind.PowerGenerator
            || kind == SessionMarkTargetKind.SecurityDoor;

    /// <summary>
    /// Whether one instance of <paramref name="kind"/> is a target of <paramref name="plan"/>. The whole selection rule of
    /// the reference terminal, per group:
    /// <list type="bullet">
    /// <item><c>-A</c> selects everything, and so does a line with no argument at all: a bare <c>NB</c> / <c>/NB</c> is
    /// answered as <c>-A</c> in the zone it came from (<see cref="SessionMarkPlan.All"/>), which is what the accepted
    /// behaviour asks for;</item>
    /// <item>a line that named nothing but a zone (<c>NB ZONE_5</c> / <c>NMAP E_11</c>) is the reference's "no filter
    /// words" case, so every group of <see cref="SelectedByEmptyFilterList"/> is in scope;</item>
    /// <item>the item groups follow their own category word (<c>RES</c>-prefix, <c>CON</c>-prefix) or a word that matches
    /// their key, public name or archetype;</item>
    /// <item>the stationary devices are reached by a word - the reference matched their name (terminals, HSUs, bulkheads,
    /// generators) or their terminal key (containers, doors) - or by <c>-A</c> / a bare line;</item>
    /// <item>a kind this build added as session-only (the ordinary door, the container body) additionally needs an explicit
    /// query, so <see cref="SessionMarkVisibility.ExplicitFacilityKind"/> still guards it - that switch is <c>-A</c>, a bare
    /// line, or a word the player typed. The security door is the one exception: the reference's own no-filter switch
    /// covered every security door of the zone, and this build's marker for a door the locks family does not own is still a
    /// security door.</item>
    /// </list>
    /// </summary>
    public static bool Selects(
        in SessionMarkPlan plan,
        SessionMarkTargetKind kind,
        string key,
        string displayName,
        string archetype,
        string facilityKind)
    {
        if (facilityKind != null
            && !SessionMarkVisibility.ExplicitFacilityKind(plan)
            && kind != SessionMarkTargetKind.SecurityDoor)
            return false;

        if (plan.All)
            return true;

        // A zone-only line: the reference's three "no filter" switches were all on, which is strictly more than its word
        // list ever gave - it adds the consumables and the HSU / bulkhead / generator / security-door families.
        if (plan.Unfiltered && SelectedByEmptyFilterList(kind))
            return true;

        if (IsOriginZoneOnly(kind) && SessionMarkFilters.IsCategorySelected(plan, CategoryOf(kind)))
            return true;

        // The reference compared its word list against the instance's own text with a plain "contains", so a partial word
        // (CELL_756, TERMINAL) reached every device family that carried it. Nothing here is a category synonym.
        return SessionMarkFilters.AnyWordMatches(plan, key)
            || SessionMarkFilters.AnyWordMatches(plan, displayName)
            || SessionMarkFilters.AnyWordMatches(plan, archetype);
    }

    /// <summary>
    /// One instance as the scan sees it, reduced to the facts the reference's decisions were made of. The scanner fills it
    /// from the live game object (its kind, its key and names, whether the query named another zone, and the three answers
    /// of the placement proofs), and <see cref="IsDisplayed"/> is the one function that turns it into "this instance is
    /// shown by this command". The regression suite drives the same function with the same struct, so a rule can never
    /// hold in the test and be missing in the render path.
    /// </summary>
    public readonly struct SessionMarkCandidate
    {
        public SessionMarkCandidate(
            SessionMarkTargetKind kind,
            string key,
            string displayName,
            string archetype,
            string facilityKind,
            bool crossZone,
            bool zoneProven,
            bool dimensionContradicts)
        {
            Kind = kind;
            Key = key;
            DisplayName = displayName;
            Archetype = archetype;
            FacilityKind = facilityKind;
            CrossZone = crossZone;
            ZoneProven = zoneProven;
            DimensionContradicts = dimensionContradicts;
        }

        /// <summary>Which of the reference's registries the instance belongs to.</summary>
        public SessionMarkTargetKind Kind { get; }

        /// <summary>The terminal item key the instance resolved, if any.</summary>
        public string Key { get; }

        /// <summary>The name the instance shows (an item's public name, a facility's title).</summary>
        public string DisplayName { get; }

        /// <summary>An item's archetype name; null for a facility.</summary>
        public string Archetype { get; }

        /// <summary>The fixed kind of an added facility, or null for every marker that existed before the session command.</summary>
        public string FacilityKind { get; }

        /// <summary>The command named another zone than the one it was issued in.</summary>
        public bool CrossZone { get; }

        /// <summary>This zone is proven for the instance - its course node or its own floor text names the query zone.</summary>
        public bool ZoneProven { get; }

        /// <summary>The instance's own course node proves a different dimension than the one the scan is aimed at.</summary>
        public bool DimensionContradicts { get; }
    }

    /// <summary>
    /// The whole per-instance decision of one command, in the order the reference terminal asked it:
    /// <list type="number">
    /// <item>the three item registries were only read while the query zone was the terminal's own zone
    /// (<c>flag4</c>, NetmapOverridePatch.cs:298/311/368/404), so an item of another zone is never answered;</item>
    /// <item>the group's own switch or word has to select it (<see cref="Selects"/>);</item>
    /// <item>its placement has to be proven for the query zone (<see cref="AcceptsPlacement"/>).</item>
    /// </list>
    /// What this function does <em>not</em> ask is whether this machine can prove the instance's cross-machine identity:
    /// the reference never did, and "cannot be shared" is not "must not be shown" (<see cref="KeepsLocalMark"/>).
    /// </summary>
    public static bool IsDisplayed(in SessionMarkPlan plan, in SessionMarkCandidate candidate)
    {
        if (candidate.CrossZone && IsOriginZoneOnly(candidate.Kind))
            return false;

        if (!Selects(plan, candidate.Kind, candidate.Key, candidate.DisplayName, candidate.Archetype, candidate.FacilityKind))
            return false;

        return AcceptsPlacement(candidate.Kind, candidate.ZoneProven, candidate.DimensionContradicts);
    }
    /// <summary>
    /// Whether an instance of <paramref name="kind"/> may be taken from the zone the scan is aimed at.
    /// <paramref name="zoneProven"/> is the answer of the two proofs the reference had: the course node of the instance and
    /// the <c>FloorItemLocation</c> text it carries (<see cref="FloorLocationNamesZone"/>). The item groups additionally
    /// require that the query zone <em>is</em> the origin zone, which the caller enforces before calling this; a device may
    /// come from another zone.
    /// <para>
    /// <paramref name="dimensionContradicts"/> is only true when the instance does have a course node and that node proves a
    /// different dimension than the one the scan is aimed at: the reference never looked at a dimension, so an instance whose
    /// zone is proven by its floor text is still accepted, while one that provably lives on another floor is refused - a mark
    /// on the wrong floor is not a mark.
    /// </para>
    /// </summary>
    public static bool AcceptsPlacement(SessionMarkTargetKind kind, bool zoneProven, bool dimensionContradicts)
    {
        if (dimensionContradicts)
            return false;

        // Without a proof of this zone the instance is never guessed at: for the item groups that is the reference's own
        // rule, and a device is proven the same way, through "zoneProven".
        return zoneProven;
    }

    /// <summary>
    /// The zone proof of one instance from the two proofs the reference had: the instance's own course node and the
    /// <c>FloorItemLocation</c> text the game stores on it. The node wins whenever this machine can place the instance -
    /// when that placement is a different zone than the query's, the floor text is not consulted at all. That is what
    /// keeps a text from making an instance pass for the query zone (or for the player's zone, once the markers are
    /// painted): a real node that contradicts the query is a contradiction, not a second chance. An instance this machine
    /// cannot place at all - no node, or a node that carries no zone - is still answered by its floor text, which is
    /// exactly the case the reference covered with that text and the case that must not disappear.
    /// </summary>
    public static bool ProvenZone(bool nodePlacementKnown, bool nodeInQueryZone, bool floorTextNamesQueryZone)
        => nodePlacementKnown ? nodeInQueryZone : floorTextNamesQueryZone;

    /// <summary>
    /// Whether one entry may be put on the wire. Two things are needed and neither is a guess: this machine proved where
    /// the instance lives (so the node and the zone an entry carries are real), and the identity is one both machines
    /// compute from the same data. A purely local key never qualifies - <see cref="SessionMarkIdentityKind.LocalInstance"/>
    /// comes from this machine's own map - and neither does an instance whose zone could not be proven, because a receiver
    /// would have to guess the node and zone the entry claims.
    /// </summary>
    public static bool IdentifiedForSharing(bool placementKnown, SessionMarkIdentityKind kind)
        => placementKnown
            && kind != SessionMarkIdentityKind.None
            && kind != SessionMarkIdentityKind.LocalInstance;

    /// <summary>
    /// Whether a selected instance is marked on the machine that scanned it. The reference never asked for a cross-machine
    /// identity: it marked every instance of its registry that the zone and the word list selected (MarkerContext.cs:64-73
    /// takes the marker straight from the component). A machine that cannot prove the identity of one instance therefore
    /// still shows the mark locally and only keeps that entry off the wire (<see cref="SessionMarkItem.IsIdentified"/> stays
    /// false, so <c>SessionMarkRuntime</c> never adds it to a shared scan): "cannot be shared" is not "must not be shown".
    /// </summary>
    public static bool KeepsLocalMark(bool identityProven) => true;

    /// <summary>
    /// Whether a <c>FloorItemLocation</c> text names <c>ZONE_&lt;zoneNumber&gt;</c>. The reference used a plain
    /// <c>Contains</c>, so <c>ZONE_1</c> also matched inside <c>ZONE_12</c>; this comparison requires the token's digits to
    /// end at a non-digit, which keeps every real answer of the reference and never marks zone 1 on a zone-12 instance.
    /// </summary>
    public static bool FloorLocationNamesZone(string floorLocation, int zoneNumber)
    {
        if (string.IsNullOrEmpty(floorLocation) || zoneNumber <= 0)
            return false;

        string token = "ZONE_" + zoneNumber;
        int from = 0;
        while (from <= floorLocation.Length - token.Length)
        {
            int at = floorLocation.IndexOf(token, from, StringComparison.OrdinalIgnoreCase);
            if (at < 0)
                return false;

            int end = at + token.Length;
            if (end >= floorLocation.Length || !IsDigit(floorLocation[end]))
                return true;

            from = at + 1;
        }

        return false;
    }

    private static bool IsDigit(char character) => character >= '0' && character <= '9';
}
