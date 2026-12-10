namespace Underdome.Domain.Stations;

/// <summary>Motivo del rifiuto di una transizione.</summary>
public enum TransitionError
{
    /// <summary>La coppia (stato, trigger) non e' nell'elenco delle transizioni ammesse.</summary>
    NotAllowed,

    /// <summary>La transizione esiste ma la fonte non puo' farla scattare.</summary>
    SourceNotAllowed,
}
