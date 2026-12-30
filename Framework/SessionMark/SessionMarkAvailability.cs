namespace Hikaria.ItemMarker.Framework;

/// <summary>
/// The item availability rule of the session index, kept free of native types so it can be exercised offline.
/// <para>
/// 1.5.3 selected an item host while it was placed in the level. That answer is the baseline here: a placed item is
/// never filtered by a raw ammo read, because an unfilled, infinite or non-counted ResourcePack/Consumable reports a
/// default zero that is not an exhaustion. The only additional rejections are a carry item that already holds its
/// payload (<c>byteState &gt; 0</c>: HSU, CELL ...) and an item whose finite, displayed count was really used up
/// (positive ammo was observed once, and the count is zero now).
/// </para>
/// </summary>
public static class SessionMarkAvailability
{
    public enum SlotFamily : byte
    {
        Other = 0,
        Consumable = 1,
        ResourcePack = 2,
        Carry = 3,
    }

    /// <summary>
    /// Whether this slot kind displays a finite, countable amount, matching the marker's own uses rule
    /// (<c>!GUIShowAmmoInfinite &amp;&amp; GUIShowAmmoTotalRel</c>, and a consumable whose maximum is one use is not counted).
    /// </summary>
    public static bool CountsAmmo(SlotFamily family, bool infiniteAmmo, bool showTotalAmmo, int consumableAmmoMax)
    {
        if (family != SlotFamily.Consumable && family != SlotFamily.ResourcePack)
            return false;
        if (infiniteAmmo || !showTotalAmmo)
            return false;
        if (family == SlotFamily.Consumable && consumableAmmoMax <= 1)
            return false;
        return true;
    }

    /// <summary>
    /// Whether an item host may be selected by a session command right now.
    /// <paramref name="seenPositiveAmmo"/> is the per-instance memory that a countable item once really carried a
    /// positive amount; without that proof a zero ammo is an unfilled/default value and never an exhaustion.
    /// </summary>
    public static bool IsAvailable(
        bool placed,
        SlotFamily family,
        bool infiniteAmmo,
        bool showTotalAmmo,
        int consumableAmmoMax,
        float ammo,
        int byteState,
        bool seenPositiveAmmo)
    {
        if (!placed)
            return false;
        if (family == SlotFamily.Carry)
            return byteState <= 0;
        if (!CountsAmmo(family, infiniteAmmo, showTotalAmmo, consumableAmmoMax))
            return true;
        return !(seenPositiveAmmo && ammo <= 0f);
    }

    /// <summary>Whether an observation of <paramref name="ammo"/> proves that this counted item really had a count.</summary>
    public static bool NotesPositiveAmmo(SlotFamily family, bool infiniteAmmo, bool showTotalAmmo, int consumableAmmoMax, float ammo)
        => CountsAmmo(family, infiniteAmmo, showTotalAmmo, consumableAmmoMax) && ammo > 0f;
}
