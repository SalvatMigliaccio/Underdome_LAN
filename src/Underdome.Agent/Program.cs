// Agente di postazione (piani 002, 036, 037). Servizio SYSTEM sulle postazioni (AG-01, SC-01); da console solo in
// sviluppo (SessionMode = CurrentUser, Q70). Sottocomandi: 'enroll' (registrazione, Q71) e 'status'.
// Nessun hook, iniezione, driver o accesso alla memoria di altri processi (AG-11..13).
using Microsoft.Extensions.DependencyInjection;
using Underdome.Agent.Enrollment;
using Underdome.Agent.Hosting;

namespace Underdome.Agent;

/// <summary>Punto d'ingresso. Classe con namespace (non istruzioni di primo livello) per non collidere con il
/// <c>Program</c> del server nei test d'integrazione che referenziano entrambi.</summary>
internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var commandLine = AgentCommandLine.Parse(args, out var usageError);
        if (commandLine is null)
        {
            await Console.Error.WriteLineAsync(usageError).ConfigureAwait(false);
            await Console.Error.WriteLineAsync(EnrollCommand.Usage).ConfigureAwait(false);
            return AgentExitCodes.Usage;
        }

        var host = AgentHostBuilder.Create(commandLine).Build();
        return commandLine.Command switch
        {
            AgentCommand.Enroll => await AgentHostRunner.RunCommandAsync(
                host,
                sp => sp.GetRequiredService<EnrollCommand>().RunAsync(commandLine.CommandArgs, CancellationToken.None)).ConfigureAwait(false),
            AgentCommand.Status => await AgentHostRunner.RunCommandAsync(
                host,
                sp => sp.GetRequiredService<StatusCommand>().RunAsync(CancellationToken.None)).ConfigureAwait(false),
            _ => await AgentHostRunner.RunAsync(host).ConfigureAwait(false),
        };
    }
}
