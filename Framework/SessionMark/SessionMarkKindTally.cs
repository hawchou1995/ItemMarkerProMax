namespace Hikaria.ItemMarker.Framework;

/// <summary>
/// How many instances of each <see cref="SessionMarkTargetKind"/> one command selected, and how many of them were allowed
/// to travel. It exists for the one receipt a field report needs: "local=17 identified=9" does not say <em>what</em> the
/// other eight were, and a scan whose items all stayed local looks exactly like a scan that only found facilities.
/// <para>
/// It counts only, never names an item, a player, a container or a path, and it is written once per receipt - the number
/// of receipts is already capped by the caller, so a report stays one line per command even in a full squad session.
/// </para>
/// Deliberately free of UnityEngine and BepInEx types so the headless verification project can link and exercise it.
/// </summary>
public sealed class SessionMarkKindTally
{
    /// <summary>One slot per <see cref="SessionMarkTargetKind"/> value; the enum is dense from 0 to 9.</summary>
    public const int KindCount = 10;

    private readonly int[] _local = new int[KindCount];
    private readonly int[] _shared = new int[KindCount];

    public int PickupReplicated { get; private set; }

    /// <summary>Counts one selected instance, and whether its entry was allowed to travel.</summary>
    public void Add(SessionMarkTargetKind kind, bool shared, SessionMarkIdentityKind identity = SessionMarkIdentityKind.None)
    {
        int index = (int)kind;
        if (index < 0 || index >= KindCount)
            return;

        _local[index]++;
        if (!shared)
            return;

        _shared[index]++;
        if (identity == SessionMarkIdentityKind.PickupReplicator)
            PickupReplicated++;
    }

    /// <summary>How many instances of one kind this command selected.</summary>
    public int LocalCount(SessionMarkTargetKind kind)
    {
        int index = (int)kind;
        return index >= 0 && index < KindCount ? _local[index] : 0;
    }

    /// <summary>How many instances of one kind this command allowed on the wire.</summary>
    public int SharedCount(SessionMarkTargetKind kind)
    {
        int index = (int)kind;
        return index >= 0 && index < KindCount ? _shared[index] : 0;
    }

    /// <summary>Total selected instances across all kinds.</summary>
    public int Total
    {
        get
        {
            int total = 0;
            for (int index = 0; index < KindCount; index++)
                total += _local[index];
            return total;
        }
    }

    /// <summary>
    /// The one-line form used in the receipt: "ResourcePack=3/2 KeyItem=1/1 …" (local/shared), in enum order and only for
    /// the kinds this command really saw; "none" when it selected nothing. Two runs of the same scan answer identically.
    /// </summary>
    public string Describe()
    {
        string text = string.Empty;
        for (int index = 0; index < KindCount; index++)
        {
            if (_local[index] == 0)
                continue;

            if (text.Length > 0)
                text += " ";

            text += ((SessionMarkTargetKind)index).ToString() + "=" + _local[index] + "/" + _shared[index];
        }

        return text.Length == 0 ? "none" : text;
    }
}
