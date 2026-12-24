namespace Hikaria.ItemMarker.Framework;

/// <summary>
/// What the live instance itself says about itself, read once by the scanner from the interop layer and then classified
/// here. Keeping the classification in one pure place is what stops an unrelated pickup from being treated as a resource
/// pack just because nothing else claimed it.
/// </summary>
public readonly struct SessionMarkItemFacts
{
    public SessionMarkItemFacts(bool isConsumable, bool isResourcePack, bool isCarryKey, string key, string publicName, string archetype)
    {
        IsConsumable = isConsumable;
        IsResourcePack = isResourcePack;
        IsCarryKey = isCarryKey;
        Key = key;
        PublicName = publicName;
        Archetype = archetype;
    }

    /// <summary>The instance carries a <c>ConsumablePickup_Core</c>.</summary>
    public bool IsConsumable { get; }

    /// <summary>The instance carries a <c>ResourcePackPickup</c> (ammo / tool refill / disinfectant).</summary>
    public bool IsResourcePack { get; }

    /// <summary>The instance carries a <c>CarryItemPickup_Core</c> (a key card, a cell, an objective item).</summary>
    public bool IsCarryKey { get; }

    /// <summary>The terminal item key this instance resolved, when it has one.</summary>
    public string Key { get; }

    public string PublicName { get; }

    public string Archetype { get; }
}

/// <summary>
/// Category rules and word matching for the session command. Two separate decisions, deliberately kept apart:
/// <list type="bullet">
/// <item><b>classification</b> asks the instance what it is (consumable component, resource-pack component, carry-key
/// component, then the shipped key prefixes) and answers "none" for anything else - a battery, a fog repeller or any other
/// pickup is never silently promoted to "resource pack";</item>
/// <item><b>selection</b> asks the plan whether that category is in scope, and otherwise whether the word the player typed
/// matches. The reference's shipped word list is no longer an answer of its own: a line with no argument is
/// <see cref="SessionMarkPlan.All"/> (the whole origin zone, like the reference's <c>-A</c>), and a line with a zone but no
/// word is the reference's empty-filter switch set. Facilities therefore need <c>-A</c>, a bare line, or an explicit word -
/// exactly the three ways the reference reached them.</item>
/// </list>
/// A line that named a word of its own is never short-circuited by a category default: those words are the whole filter.
/// </summary>
public static class SessionMarkFilters
{
    /// <summary>
    /// The word list the reference terminal rewrote a bare <c>NMAP</c> to (NetmapOverridePatch.cs:50-53). No command
    /// selects from it any more: a bare <c>NB</c> is answered by <see cref="SessionMarkPlan.All"/>, i.e. by the whole zone
    /// the command came from, which is what the reference's own <c>-A</c> did there. It stays as the documented reference
    /// list, and the regression suite replays the previous build's answer from it.
    /// </summary>
    public static readonly string[] DefaultWords =
    {
        "RES", "KEY_", "BULKHEAD_KEY_", "PID_", "DATA_CUBE_", "CELL_", "FOG_TURBINE", "GLP_", "GLP-2", "GLP_2",
        "PD_", "OSIP_", "HDD_", "DATA_SPHERE_", "ID_", "TERMINAL",
    };

    /// <summary>Terminal-key prefixes the reference treated as a key item (a loose carry, not a resource pack).</summary>
    private static readonly string[] KeyItemPrefixes =
    {
        "KEY_", "ID_", "BULKHEAD_KEY_", "CELL_", "OSIP_", "FOG_TURBINE", "GLP-2_", "PD_", "DATA_CUBE_", "HDD_",
        "PLANT_", "GLP_", "GLP_2", "DATA_SPHERE_", "PID_",
    };

    /// <summary>Resource-pack keys the reference scanned as resources (a pickup that refills a carried tool or pack).</summary>
    public static bool IsResourceKey(string key)
        => !string.IsNullOrEmpty(key)
            && (key.Contains("PACK", StringComparison.OrdinalIgnoreCase)
                || key.StartsWith("TOOL_REFILL", StringComparison.OrdinalIgnoreCase)
                || key.StartsWith("DISINFECT_PACK", StringComparison.OrdinalIgnoreCase));

    /// <summary>True for the key-item prefixes above; used when the item does not sit in a consumable component.</summary>
    public static bool IsKeyItemKey(string key)
    {
        if (string.IsNullOrEmpty(key))
            return false;

        for (int index = 0; index < KeyItemPrefixes.Length; index++)
        {
            if (key.StartsWith(KeyItemPrefixes[index], StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>
    /// The category of one instance, or null when it is not a session-markable kind at all. The component facts win over the
    /// key prefixes, and nothing falls back to a default category: an instance nobody claimed stays unclassified and is
    /// therefore never marked by a category word.
    /// </summary>
    public static SessionMarkCategory? Classify(in SessionMarkItemFacts facts)
    {
        if (facts.IsConsumable)
            return SessionMarkCategory.Consumable;

        if (facts.IsResourcePack)
            return SessionMarkCategory.ResourcePack;

        if (facts.IsCarryKey)
            return SessionMarkCategory.KeyItem;

        if (IsResourceKey(facts.Key))
            return SessionMarkCategory.ResourcePack;

        if (IsKeyItemKey(facts.Key))
            return SessionMarkCategory.KeyItem;

        return null;
    }

    /// <summary>
    /// Resource packs, consumables and loose key items may only be found in the zone the command was issued in (the
    /// reference terminal behaved the same way); the fixed facilities this mod already marks may be queried in another
    /// explicitly named zone.
    /// </summary>
    public static bool AllowsOtherZone(SessionMarkCategory category) => category == SessionMarkCategory.Facility;

    /// <summary>
    /// Whether this category is in scope before any word is looked at. Facilities are deliberately not here: they are only
    /// selected by a word, which is what the shipped default list is for.
    /// </summary>
    public static bool IsCategorySelected(in SessionMarkPlan plan, SessionMarkCategory category)
    {
        if (plan.All)
            return true;

        switch (category)
        {
            case SessionMarkCategory.ResourcePack:
                return plan.Resources;
            case SessionMarkCategory.Consumable:
                return plan.Consumables;
            default:
                // The loose key items have no category word of their own: the reference reached them through its word
                // list and through a word that matched their key, and this build answers them through -A (which is also
                // what a bare NB is), through a zone-only line, or through the word the player typed.
                return false;
        }
    }

    /// <summary>
    /// Final decision for one candidate: <c>-A</c>, or its category is in scope, or one of the effective words matches its
    /// key, its public name or its archetype as a case-insensitive "contains" (so a partial word like <c>CELL_756</c>
    /// works). A category word never doubles as a key word.
    /// </summary>
    public static bool Matches(in SessionMarkPlan plan, SessionMarkCategory category, string key, string displayName, string archetype)
    {
        if (plan.All || IsCategorySelected(plan, category))
            return true;

        return AnyWordMatches(plan, key) || AnyWordMatches(plan, displayName) || AnyWordMatches(plan, archetype);
    }

    /// <summary>The words the line itself carried; a line that named none is answered by <see cref="SessionMarkPlan.All"/>.</summary>
    public static string[] EffectiveWords(in SessionMarkPlan plan) => plan.ItemFilters;

    /// <summary>Case-insensitive "contains" over the effective word set; an empty value never matches.</summary>
    public static bool AnyWordMatches(in SessionMarkPlan plan, string value)
    {
        if (string.IsNullOrEmpty(value))
            return false;

        string[] words = EffectiveWords(plan);
        for (int index = 0; index < words.Length; index++)
        {
            string word = words[index];
            if (word.Length == 0)
                continue;

            if (value.Contains(word, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }
}
