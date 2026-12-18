namespace Underdome.Shell.Hosting;

/// <summary>
/// Tipo di build della shell (piano 051, par. 5.2; Q88 = A): solo la build Debug, usata da <c>dev.ps1 -Only Station</c>, legge
/// ambiente, riga di comando e <c>appsettings.Development.json</c>. La build Release (l'unica nei pacchetti delle postazioni)
/// e' sempre <c>Production</c> e legge solo <c>appsettings.json</c> della cartella d'installazione.
/// </summary>
// Req: SC-01, NF-09
internal static class ShellBuild
{
#if DEBUG
    public const bool IsDevelopmentBuild = true;
#else
    public const bool IsDevelopmentBuild = false;
#endif
}
