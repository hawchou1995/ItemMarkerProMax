namespace Hikaria.ItemMarker.Framework;

/// <summary>
/// The coarse phase of the game the session command cares about. The interop layer maps the game's own state names onto
/// this, which keeps the decision below free of any game type and therefore assertable without a game.
/// </summary>
public enum SessionMarkPhase
{
    /// <summary>No expedition: menus, the lobby, offline, the elevator before a level exists.</summary>
    Outside = 0,

    /// <summary>A level is being built or the elevator is moving; the run has not ended.</summary>
    Loading = 1,

    /// <summary>On the level (including the in-level "slim" state).</summary>
    InLevel = 2,

    /// <summary>The level summary after the run ended.</summary>
    LevelEnd = 3,

    /// <summary>The game is rewinding to a stored checkpoint; nothing may be dropped here.</summary>
    CaptureRecall = 4,

    /// <summary>Expedition success / failure / abort.</summary>
    Result = 5,
}

public enum SessionMarkTransition
{
    /// <summary>Nothing about this run changes.</summary>
    None = 0,

    /// <summary>The run is over: marks, captured checkpoints and in-flight packets all go.</summary>
    EndExpedition = 1,

    /// <summary>The run continues, but a fresh random value is taken so nothing from before can still be accepted.</summary>
    Rotate = 2,
}

/// <summary>
/// Distinguishes "a real new expedition or the session ended" from "the game rewound to a checkpoint". The one thing this
/// must never do is treat every state that is not <c>InLevel</c> as the end of the run: the rollback passes through exactly
/// such a state, and the checkpoint snapshot has to survive it.
/// </summary>
public static class SessionMarkLifecycle
{
    /// <summary>Ordinary join buffers are not a rollback and must never pause the NB drain.</summary>
    public static bool StartsRecall(bool recallCommand, bool checkpointReceive) => recallCommand || checkpointReceive;

    /// <summary>
    /// The decision for one state change. <paramref name="recallInProgress"/> is set while the game reported a recall
    /// buffer command, so an intermediate state during a rollback is never mistaken for the end of the run.
    /// </summary>
    public static SessionMarkTransition Transition(SessionMarkPhase previous, SessionMarkPhase next, bool recallInProgress)
    {
        if (previous == next)
            return SessionMarkTransition.None;

        // A rollback owns the whole transition: the snapshot is restored when it completes, and nothing is dropped here.
        if (recallInProgress || next == SessionMarkPhase.CaptureRecall)
            return SessionMarkTransition.None;

        // Leaving the expedition for good: menus and lobby, the summary screen, or the result screen of this run.
        if (next == SessionMarkPhase.Outside || next == SessionMarkPhase.LevelEnd || next == SessionMarkPhase.Result)
            return SessionMarkTransition.EndExpedition;

        // A level became live: the run continues, but this machine takes a fresh random value, so a packet of the previous
        // level - same lobby, same session, same zone numbers - cannot be accepted here.
        if (next == SessionMarkPhase.InLevel)
            return SessionMarkTransition.Rotate;

        return SessionMarkTransition.None;
    }

    /// <summary>
    /// What a completed rollback does: with a snapshot of ours the marks of that snapshot come back; without one the current
    /// marks are cleared, because the game just rewound to a state that never contained them.
    /// </summary>
    public static bool RollbackRestores(bool hasSnapshot) => hasSnapshot;
}
