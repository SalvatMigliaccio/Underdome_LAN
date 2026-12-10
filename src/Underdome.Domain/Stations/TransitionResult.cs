using Underdome.Contracts.Stations;

namespace Underdome.Domain.Stations;

/// <summary>
/// Esito di <see cref="StationStateMachine.Apply(StationState, StationTrigger)"/>:
/// <see cref="State"/> e' il nuovo stato se riuscita, lo stato invariato se rifiutata.
/// </summary>
public readonly record struct TransitionResult(bool IsSuccess, StationState State, TransitionError? Error)
{
    internal static TransitionResult Success(StationState state) => new(true, state, null);

    internal static TransitionResult Rejected(StationState current, TransitionError error) => new(false, current, error);
}
