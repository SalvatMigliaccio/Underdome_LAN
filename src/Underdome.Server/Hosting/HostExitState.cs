namespace Underdome.Server.Hosting;

/// <summary>
/// Codice di uscita scelto da chi ferma l'host (per esempio <see cref="BoundAddressesVerifier"/>);
/// lo restituisce <see cref="HostRunner"/> dopo l'arresto. Singleton, niente stato statico.
/// </summary>
public sealed class HostExitState
{
    private int _exitCode;

    public int ExitCode => Volatile.Read(ref _exitCode);

    public void Fail(int exitCode) => Volatile.Write(ref _exitCode, exitCode);
}
