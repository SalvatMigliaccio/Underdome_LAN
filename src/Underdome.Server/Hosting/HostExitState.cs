namespace Underdome.Server.Hosting;

/// <summary>
/// Codice di uscita scelto da chi ferma l'host o interrompe l'avvio (D-30): per esempio
/// <see cref="BoundAddressesVerifier"/>, l'inizializzazione del database o dei certificati.
/// Lo restituisce <see cref="HostRunner"/> dopo l'arresto e anche quando l'avvio termina con un'eccezione.
/// Singleton, niente stato statico.
/// </summary>
public sealed class HostExitState
{
    private int _exitCode;

    public int ExitCode => Volatile.Read(ref _exitCode);

    public void Fail(int exitCode) => Volatile.Write(ref _exitCode, exitCode);
}
