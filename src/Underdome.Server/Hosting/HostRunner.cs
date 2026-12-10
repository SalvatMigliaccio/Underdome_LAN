using System.Net.Sockets;
using Microsoft.AspNetCore.Connections;
using Microsoft.Extensions.Options;

namespace Underdome.Server.Hosting;

/// <summary>
/// Esegue l'host e traduce gli errori di avvio in codici di uscita (piano 007, par. 5.5):
/// 0 uscita normale, 1 errore non gestito, 2 porta occupata, 3 configurazione non valida.
/// Se chi ha rilevato l'errore ha gia' impostato un codice in <see cref="HostExitState"/> (D-30: database,
/// certificati, ACL), quel codice vale anche quando l'avvio termina con un'eccezione: il componente ha gia'
/// scritto il proprio evento Critical, qui si aggiunge solo l'evento 1004 con il codice.
/// </summary>
// Req: SV-05, SV-01 - con un codice diverso da 0 il Gestore servizi riprova (Q09).
public static class HostRunner
{
    public static async Task<int> RunAsync(WebApplication app, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);

        // Logger e configurazione si prendono prima dell'avvio: dopo il Dispose non sarebbero piu' usabili.
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(HostRunner).FullName!);
        var configuration = app.Services.GetRequiredService<IConfiguration>();
        var exitState = app.Services.GetRequiredService<HostExitState>();
        var configuredUrls = TransportSecurityRules.ConfiguredUrls(configuration);

        try
        {
            try
            {
                await app.StartAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception) when (exitState.ExitCode != HostExitCodes.Success)
            {
                // Req: D-30 - nessun 1002: la causa e' nell'evento del componente che ha interrotto l'avvio.
                HostingLog.StartupAborted(logger, exitState.ExitCode);
                return exitState.ExitCode;
            }
            catch (Exception ex) when (IsAddressInUse(ex))
            {
                // Solo gli indirizzi configurati: mai le sezioni Certificate.
                HostingLog.PortInUse(logger, configuredUrls);
                return HostExitCodes.PortInUse;
            }
            catch (Exception ex) when (Find<OptionsValidationException>(ex) is not null)
            {
                var failures = ValidationFailures(ex);
                HostingLog.InvalidConfiguration(logger, failures);
                return HostExitCodes.InvalidConfiguration;
            }

            await app.WaitForShutdownAsync(cancellationToken).ConfigureAwait(false);
            return exitState.ExitCode;
        }
#pragma warning disable CA1031 // Ultima barriera del processo: ogni errore diventa log Critical e codice di uscita 1.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            HostingLog.HostCrashed(logger, ex);
            return HostExitCodes.Crashed;
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static T? Find<T>(Exception exception)
        where T : Exception
        => Flatten(exception).OfType<T>().FirstOrDefault();

    private static List<string> ValidationFailures(Exception exception)
        => Flatten(exception).OfType<OptionsValidationException>().SelectMany(e => e.Failures).Distinct().ToList();

    private static IEnumerable<Exception> Flatten(Exception exception)
    {
        var pending = new Stack<Exception>();
        pending.Push(exception);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            yield return current;
            if (current is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions)
                {
                    pending.Push(inner);
                }
            }
            else if (current.InnerException is { } inner)
            {
                pending.Push(inner);
            }
        }
    }

    // Kestrel su Windows segnala la porta occupata come IOException con AddressInUseException interna;
    // SocketException(AddressAlreadyInUse) resta come ripiego per altri trasporti.
    internal static bool IsAddressInUse(Exception exception)
        => Flatten(exception).Any(e => e is AddressInUseException
            || e is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse });
}
