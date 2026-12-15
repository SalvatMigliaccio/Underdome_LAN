using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Underdome.Agent.Configuration;

namespace Underdome.Agent.Hosting;

/// <summary>
/// Esegue l'host o un sottocomando e traduce gli errori in codici di uscita (piano 036, par. 5.1; come D-30 sul
/// server): 0 ok, 1 errore operativo o imprevisto, 2 uso errato, 3 configurazione o dati non validi.
/// </summary>
// Req: AG-01, NF-09
internal static class AgentHostRunner
{
    /// <summary>Esecuzione normale (servizio o console) fino all'arresto.</summary>
    public static async Task<int> RunAsync(IHost host, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(host);
        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AgentHostRunner).FullName!);
        try
        {
            if (!TryValidateOptions(host.Services, logger))
            {
                return AgentExitCodes.InvalidConfiguration;
            }

            try
            {
                await host.StartAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (AgentStartupException ex)
            {
                // Req: D-30 - il componente ha gia' scritto il proprio evento Critical.
                AgentLog.StartupAborted(logger, ex.ExitCode);
                return ex.ExitCode;
            }
            catch (OptionsValidationException ex)
            {
                LogInvalidOptions(host.Services, logger, ex);
                return AgentExitCodes.InvalidConfiguration;
            }

            await host.WaitForShutdownAsync(cancellationToken).ConfigureAwait(false);
            return AgentExitCodes.Success;
        }
#pragma warning disable CA1031 // Ultima barriera del processo: ogni errore diventa log Critical e codice 1.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            AgentLog.AgentCrashed(logger, ex);
            return AgentExitCodes.OperationalError;
        }
        finally
        {
            if (host is IAsyncDisposable asyncDisposable)
            {
                await asyncDisposable.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                host.Dispose();
            }
        }
    }

    /// <summary>Esegue un sottocomando (<c>enroll</c>, <c>status</c>) con le opzioni gia' validate.</summary>
    public static async Task<int> RunCommandAsync(IHost host, Func<IServiceProvider, Task<int>> command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(command);
        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AgentHostRunner).FullName!);
        try
        {
            if (!TryValidateOptions(host.Services, logger))
            {
                return AgentExitCodes.InvalidConfiguration;
            }

            cancellationToken.ThrowIfCancellationRequested();
            return await command(host.Services).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return AgentExitCodes.OperationalError;
        }
#pragma warning disable CA1031 // Ultima barriera del sottocomando.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            AgentLog.AgentCrashed(logger, ex);
            return AgentExitCodes.OperationalError;
        }
        finally
        {
            host.Dispose();
        }
    }

    /// <summary>Legge le opzioni (binding e validazione); in caso di errore scrive gli eventi e restituisce falso.</summary>
    internal static bool TryValidateOptions(IServiceProvider services, ILogger logger)
    {
        try
        {
            _ = services.GetRequiredService<IOptions<AgentOptions>>().Value;
            return true;
        }
        catch (OptionsValidationException ex)
        {
            LogInvalidOptions(services, logger, ex);
            return false;
        }
        catch (InvalidOperationException ex)
        {
            // Valore non convertibile (es. SessionMode sconosciuto): il messaggio del binder riporta solo la chiave.
            string[] failures = [ex.Message];
            AgentLog.InvalidConfiguration(logger, failures);
            return false;
        }
    }

    private static void LogInvalidOptions(IServiceProvider services, ILogger logger, OptionsValidationException ex)
    {
        AgentLog.InvalidConfiguration(logger, ex.Failures);
        if (ex.Failures.Any(f => f.StartsWith(AgentOptionsValidator.SessionModeFailure, StringComparison.Ordinal)))
        {
            var environment = services.GetRequiredService<IHostEnvironment>().EnvironmentName;
            AgentLog.SessionModeNotAllowed(logger, environment);
        }
    }
}
