namespace Hikaria.ItemMarker.Framework;

/// <summary>
/// Rate policy behind the optional <c>[Diagnostics] MarkerPlacement</c> log: the switch is off by default, an enabled run
/// writes at most <see cref="MaximumLines"/> lines in total, and one marker only repeats its line after it moved further
/// than <see cref="PositionThreshold"/> world units or its holder scale changed by more than <see cref="ScaleThreshold"/>.
/// </summary>
/// <remarks>
/// Split from the Unity side on purpose: the whole budget/change rule is plain arithmetic, so the verification project can
/// prove that a disabled switch writes nothing, that the cap is a hard 200 lines and that one marker cannot flood the log
/// by sitting in one place. The formatter lives in <c>MarkerPlacementDiagnostics</c>, which only calls
/// <see cref="ShouldLog"/> and writes the line it gets permission for.
/// <para>
/// Nothing here is fed back into the marker: the state is a record of what was already logged, never an input of the
/// placement compensation.
/// </para>
/// </remarks>
public sealed class MarkerPlacementLogBudget
{
    /// <summary>Hard upper bound of diagnostic lines per session, so an enabled run cannot flood the log.</summary>
    public const int MaximumLines = 200;

    /// <summary>A repeat needs the marker to have moved more than this many world units (squared internally).</summary>
    public const float PositionThreshold = 0.5f;

    /// <summary>A repeat needs the holder scale to have changed by more than this amount.</summary>
    public const float ScaleThreshold = 0.01f;

    /// <summary>Upper bound of tracked markers, so the bookkeeping itself stays bounded.</summary>
    public const int MaximumTrackedMarkers = 512;

    private readonly Dictionary<int, Sample> _last = new();
    private readonly float _positionThresholdSquared = PositionThreshold * PositionThreshold;

    /// <summary>Lines this budget has granted so far; <c>0</c> while the switch is off.</summary>
    public int LinesWritten { get; private set; }

    /// <summary>True once <see cref="MaximumLines"/> lines were written; every later request is refused.</summary>
    public bool Exhausted => LinesWritten >= MaximumLines;

    /// <summary>Markers the budget currently remembers; bounded by <see cref="MaximumTrackedMarkers"/>.</summary>
    public int TrackedMarkers => _last.Count;

    /// <summary>
    /// True when the caller may write one line for this marker now. <paramref name="enabled"/> is the user's switch: while
    /// it is false this method records nothing and always answers false, i.e. a run with the switch off produces no output
    /// at all rather than "output that is formatted and dropped".
    /// </summary>
    public bool ShouldLog(bool enabled, int markerId, float positionX, float positionY, float positionZ, float holderScale)
    {
        if (!enabled || LinesWritten >= MaximumLines)
            return false;

        if (!float.IsFinite(positionX) || !float.IsFinite(positionY) || !float.IsFinite(positionZ) || !float.IsFinite(holderScale))
            return false;

        var sample = new Sample(positionX, positionY, positionZ, holderScale);
        if (_last.TryGetValue(markerId, out Sample previous))
        {
            if (!HasChanged(previous, sample))
                return false;

            _last[markerId] = sample;
        }
        else
        {
            if (_last.Count >= MaximumTrackedMarkers)
                return false;

            _last[markerId] = sample;
        }

        LinesWritten++;
        return true;
    }

    /// <summary>Forgets every marker and resets the counter; used when the switch is turned off and by the tests.</summary>
    public void Reset()
    {
        _last.Clear();
        LinesWritten = 0;
    }

    private bool HasChanged(Sample previous, Sample current)
    {
        if (MathF.Abs(current.HolderScale - previous.HolderScale) > ScaleThreshold)
            return true;

        float dx = current.X - previous.X;
        float dy = current.Y - previous.Y;
        float dz = current.Z - previous.Z;
        return dx * dx + dy * dy + dz * dz > _positionThresholdSquared;
    }

    private readonly struct Sample
    {
        public Sample(float x, float y, float z, float holderScale)
        {
            X = x;
            Y = y;
            Z = z;
            HolderScale = holderScale;
        }

        public float X { get; }
        public float Y { get; }
        public float Z { get; }
        public float HolderScale { get; }
    }
}
