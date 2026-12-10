using Underdome.Contracts.Stations;

namespace Underdome.Domain.Stations;

/// <summary>Una transizione ammessa della macchina a stati.</summary>
public sealed record StationTransition(StationState From, StationTrigger Trigger, StationState To);
