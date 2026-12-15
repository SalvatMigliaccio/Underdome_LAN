using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text;
using Underdome.Agent.Configuration;
using Underdome.Agent.Tls;

namespace Underdome.Agent.Enrollment;

/// <summary>Console dei sottocomandi (<c>enroll</c>, <c>status</c>). Interfaccia per i test.</summary>
internal interface IAgentConsole
{
    void WriteLine(string message);

    void WriteError(string message);

    /// <summary>Legge un valore senza eco (codice di registrazione, Q71).</summary>
    string? ReadSecret(string prompt);
}

/// <summary>Console reale: il codice digitato non compare a video e non resta nella cronologia dei comandi.</summary>
internal sealed class SystemAgentConsole : IAgentConsole
{
    public void WriteLine(string message) => Console.Out.WriteLine(message);

    public void WriteError(string message) => Console.Error.WriteLine(message);

    public string? ReadSecret(string prompt)
    {
        Console.Out.Write(prompt);
        if (Console.IsInputRedirected)
        {
            var line = Console.In.ReadLine();
            Console.Out.WriteLine();
            return line;
        }

        var buffer = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                Console.Out.WriteLine();
                return buffer.ToString();
            }

            if (key.Key == ConsoleKey.Escape)
            {
                Console.Out.WriteLine();
                return null;
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (buffer.Length > 0)
                {
                    buffer.Length--;
                }

                continue;
            }

            if (!char.IsControl(key.KeyChar) && buffer.Length < 64)
            {
                buffer.Append(key.KeyChar);
            }
        }
    }
}

/// <summary>Verifica dell'elevazione per <c>enroll</c> in <c>Wts</c>. Interfaccia per i test.</summary>
// Req: SC-01
internal interface IElevationCheck
{
    bool IsElevated();
}

/// <summary>Processo elevato = token con il gruppo Administrators attivo.</summary>
internal sealed class WindowsElevationCheck : IElevationCheck
{
    public bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}

/// <summary>MAC della scheda usata per raggiungere il server (WL-01). Interfaccia per i test.</summary>
internal interface IMacAddressResolver
{
    /// <summary>MAC normalizzato <c>AA-BB-CC-DD-EE-FF</c>, o <see langword="null"/> se non determinabile.</summary>
    Task<string?> ResolveAsync(Uri server, CancellationToken cancellationToken);
}

/// <summary>
/// Sceglie l'indirizzo IPv4 locale che il sistema userebbe verso il server (<see cref="Socket.Connect(EndPoint)"/> UDP,
/// nessun pacchetto inviato) e ne prende la scheda con <see cref="NetworkInterface"/>; oppure
/// <c>Agent:MacAddressOverride</c>. Verso un host di loopback (sviluppo) usa la prima scheda attiva con MAC.
/// </summary>
// Req: WL-01
internal sealed class MacAddressResolver : IMacAddressResolver
{
    private readonly string _override;

    public MacAddressResolver(string? macAddressOverride)
    {
        _override = macAddressOverride ?? string.Empty;
    }

    public async Task<string?> ResolveAsync(Uri server, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(server);
        if (!string.IsNullOrWhiteSpace(_override))
        {
            return MacAddressFormat.TryNormalize(_override, out var configured) ? configured : null;
        }

        IPAddress? local = null;
        try
        {
            var addresses = IPAddress.TryParse(server.IdnHost, out var literal)
                ? [literal]
                : await Dns.GetHostAddressesAsync(server.IdnHost, cancellationToken).ConfigureAwait(false);
            var target = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addresses.FirstOrDefault();
            if (target is not null && !IPAddress.IsLoopback(target))
            {
                using var socket = new Socket(target.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
                socket.Connect(new IPEndPoint(target, server.Port > 0 ? server.Port : 443));
                local = (socket.LocalEndPoint as IPEndPoint)?.Address;
            }
        }
        catch (SocketException)
        {
            local = null;
        }

        var interfaces = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .ToList();

        if (local is not null)
        {
            foreach (var nic in interfaces)
            {
                if (nic.GetIPProperties().UnicastAddresses.Any(u => u.Address.Equals(local))
                    && MacAddressFormat.TryFormat(nic.GetPhysicalAddress().GetAddressBytes(), out var mac))
                {
                    return mac;
                }
            }
        }

        foreach (var nic in interfaces.Where(n => n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)
                     .Concat(interfaces))
        {
            if (MacAddressFormat.TryFormat(nic.GetPhysicalAddress().GetAddressBytes(), out var mac))
            {
                return mac;
            }
        }

        return null;
    }
}

/// <summary>Crea il gestore HTTP con la validazione TLS fissata. Interfaccia per i test (gestore finto).</summary>
internal interface IAgentHttpHandlerFactory
{
    HttpMessageHandler Create(ServerCertificateValidator validator);
}

/// <summary><see cref="SocketsHttpHandler"/> senza redirect, senza proxy e con la sola CA della sala (SC-13).</summary>
internal sealed class AgentHttpHandlerFactory : IAgentHttpHandlerFactory
{
    public HttpMessageHandler Create(ServerCertificateValidator validator)
    {
        ArgumentNullException.ThrowIfNull(validator);
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            SslOptions = { RemoteCertificateValidationCallback = validator.Validate },
        };
    }
}
