using Microsoft.Extensions.Options;
using Microsoft.Win32;
using Underdome.Agent.Catalog;
using Underdome.Agent.Configuration;
using Underdome.Contracts.Agents;

namespace Underdome.Agent.Launching;

/// <summary>
/// Comando di apertura dei link dei launcher registrato <b>solo</b> nel registro del computer (piano 044, par. 5.1, Q62):
/// <c>HKLM\SOFTWARE\Classes\&lt;schema&gt;\shell\open\command</c>. Nessuna lettura del registro dell'utente: un cliente
/// potrebbe registrarvi un proprio gestore.
/// </summary>
// Req: AG-07, SC-01, SC-03
internal interface ILauncherHandlerRegistry
{
    /// <summary>Valore predefinito della chiave (vista a 64 bit, poi 32 bit), o <see langword="null"/>.</summary>
    string? ReadMachineOpenCommand(string scheme);
}

/// <inheritdoc cref="ILauncherHandlerRegistry"/>
internal sealed class RegistryLauncherHandlerRegistry : ILauncherHandlerRegistry
{
    public string? ReadMachineOpenCommand(string scheme)
    {
        if (LaunchCommandShape.AllowedSchemes.All(s => !string.Equals(s.Scheme, scheme, StringComparison.Ordinal)))
        {
            return null;
        }

        return Read(RegistryView.Registry64, scheme) ?? Read(RegistryView.Registry32, scheme);
    }

    private static string? Read(RegistryView view, string scheme)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var key = root.OpenSubKey($@"SOFTWARE\Classes\{scheme}\shell\open\command", writable: false);
            return key?.GetValue(null) is string command && !string.IsNullOrWhiteSpace(command) ? command : null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}

/// <summary>Perché un comando non si può avviare.</summary>
internal enum LaunchResolveFailure
{
    None,

    /// <summary>Comando della voce non valido (forma, schema non ammesso, eseguibile assente).</summary>
    InvalidCommand,

    /// <summary>Gestore del link assente in <c>HKLM</c>, non interpretabile o vietato.</summary>
    HandlerInvalid,
}

/// <summary>Esito della risoluzione: eseguibile e argomenti da avviare come utente cliente, oppure il motivo del rifiuto.</summary>
internal sealed record LaunchResolution(string? ExecutablePath, string? Arguments, LaunchResolveFailure Failure, string? Scheme)
{
    public bool IsSuccess => Failure == LaunchResolveFailure.None;

    public static LaunchResolution Ok(string executablePath, string? arguments, string? scheme = null) =>
        new(executablePath, arguments, LaunchResolveFailure.None, scheme);

    public static LaunchResolution Fail(LaunchResolveFailure failure, string? scheme = null) => new(null, null, failure, scheme);
}

/// <summary>
/// Traduce il comando di una voce del catalogo in eseguibile + argomenti (piano 044, par. 5.1; Q62 proposta A):
/// <list type="bullet">
/// <item><b>eseguibile</b> <c>X:\…\*.exe</c> (forma ricontrollata, file esistente) con i suoi <c>LaunchArguments</c>;</item>
/// <item><b>link</b> di uno schema in <c>Agent:Launch:AllowedSchemes</c>: gestore letto solo da <c>HKLM</c>, diviso in eseguibile
///   (assoluto, esistente, non in <c>Agent:Launch:ForbiddenHandlerExecutables</c>) e argomenti; <c>%1</c> (con o senza
///   virgolette) sostituito dal link tra virgolette, altrimenti il link si aggiunge in fondo tra virgolette.</item>
/// </list>
/// Mai interpreti di comandi, mai <c>ShellExecute</c>.
/// </summary>
// Req: AG-07, SC-03, SC-01
internal sealed class LaunchCommandResolver
{
    private readonly ILauncherHandlerRegistry _registry;
    private readonly IFileProbe _files;
    private readonly HashSet<string> _allowedSchemes;
    private readonly HashSet<string> _forbiddenHandlers;

    public LaunchCommandResolver(ILauncherHandlerRegistry registry, IFileProbe files, IOptions<AgentOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _registry = registry;
        _files = files;
        _allowedSchemes = new HashSet<string>(options.Value.Launch.AllowedSchemes, StringComparer.Ordinal);
        _forbiddenHandlers = new HashSet<string>(options.Value.Launch.ForbiddenHandlerExecutables, StringComparer.OrdinalIgnoreCase);
    }

    public LaunchResolution Resolve(AgentCatalogItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!LaunchCommandShape.IsValid(item.LaunchCommand, item.LaunchArguments, out var kind, out _))
        {
            return LaunchResolution.Fail(LaunchResolveFailure.InvalidCommand);
        }

        if (kind == LaunchCommandKind.Executable)
        {
            return _files.FileExists(item.LaunchCommand)
                ? LaunchResolution.Ok(item.LaunchCommand, string.IsNullOrEmpty(item.LaunchArguments) ? null : item.LaunchArguments)
                : LaunchResolution.Fail(LaunchResolveFailure.InvalidCommand);
        }

        var scheme = LaunchCommandShape.TryGetScheme(item.LaunchCommand);
        if (scheme is null || !_allowedSchemes.Contains(scheme) || item.LaunchCommand.Contains('"', StringComparison.Ordinal))
        {
            return LaunchResolution.Fail(LaunchResolveFailure.InvalidCommand, scheme);
        }

        var handler = _registry.ReadMachineOpenCommand(scheme);
        if (handler is null || !TrySplit(handler, out var executable, out var arguments) || !IsAllowedHandler(executable))
        {
            return LaunchResolution.Fail(LaunchResolveFailure.HandlerInvalid, scheme);
        }

        return LaunchResolution.Ok(executable, SubstituteLink(arguments, item.LaunchCommand), scheme);
    }

    /// <summary>
    /// Divide il comando del gestore in eseguibile e argomenti: percorso tra virgolette, oppure senza virgolette fino al primo
    /// <c>.exe</c> seguito da uno spazio o dalla fine. Falso se non si riconosce un <c>.exe</c>.
    /// </summary>
    internal static bool TrySplit(string command, out string executable, out string arguments)
    {
        executable = string.Empty;
        arguments = string.Empty;
        var text = command.Trim();
        if (text.Length == 0 || text.Any(char.IsControl))
        {
            return false;
        }

        if (text[0] == '"')
        {
            var close = text.IndexOf('"', 1);
            if (close < 2)
            {
                return false;
            }

            executable = text[1..close];
            arguments = text[(close + 1)..].Trim();
            return arguments.Length == 0 || text[close + 1] == ' ';
        }

        var search = 0;
        while (true)
        {
            var index = text.IndexOf(".exe", search, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
            {
                return false;
            }

            var end = index + 4;
            if (end == text.Length || text[end] == ' ')
            {
                executable = text[..end];
                arguments = text[end..].Trim();
                return true;
            }

            search = end;
        }
    }

    /// <summary>Sostituisce <c>"%1"</c> e <c>%1</c> con il link tra virgolette; senza <c>%1</c> lo aggiunge in fondo.</summary>
    internal static string SubstituteLink(string arguments, string link)
    {
        var quoted = "\"" + link + "\"";
        if (!arguments.Contains("%1", StringComparison.Ordinal))
        {
            return arguments.Length == 0 ? quoted : arguments + " " + quoted;
        }

        return arguments.Replace("\"%1\"", quoted, StringComparison.Ordinal).Replace("%1", quoted, StringComparison.Ordinal);
    }

    private bool IsAllowedHandler(string executable)
    {
        if (executable.Length < 7
            || !Path.IsPathFullyQualified(executable)
            || executable.StartsWith(@"\\", StringComparison.Ordinal)
            || executable.Contains('%', StringComparison.Ordinal)
            || executable.Contains('"', StringComparison.Ordinal)
            || !executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !_forbiddenHandlers.Contains(Path.GetFileName(executable)) && _files.FileExists(executable);
    }
}
