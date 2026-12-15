using System.Globalization;

namespace Underdome.Agent.TestApp;

/// <summary>
/// Eseguibile di prova (piano 040, par. 5.6):
/// <list type="bullet">
/// <item>senza argomenti: resta in attesa (al massimo 10 minuti, per non lasciare processi orfani) finche' non viene terminato;</item>
/// <item><c>--exit-code N</c>: esce subito con il codice N;</item>
/// <item><c>--signal-file percorso</c>: esce con 0 quando il file esiste.</item>
/// </list>
/// </summary>
internal static class Program
{
    private static readonly TimeSpan MaxLifetime = TimeSpan.FromMinutes(10);

    public static async Task<int> Main(string[] args)
    {
        if (args is ["--exit-code", var code])
        {
            return int.Parse(code, CultureInfo.InvariantCulture);
        }

        var deadline = DateTime.UtcNow + MaxLifetime;
        var signalFile = args is ["--signal-file", var path] ? path : null;
        while (DateTime.UtcNow < deadline)
        {
            if (signalFile is not null && File.Exists(signalFile))
            {
                return 0;
            }

            await Task.Delay(50).ConfigureAwait(false);
        }

        return 2;
    }
}
