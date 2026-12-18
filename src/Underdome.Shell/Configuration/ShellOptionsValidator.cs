using System.IO;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Underdome.Shell.Configuration;

/// <summary>
/// Validazione della sezione <c>Shell</c> all'avvio (piano 042, par. 5.1). Configurazione non valida: la shell non parte
/// (codice 3) e l'agente la riavvia; il motivo resta nel registro eventi.
/// </summary>
// Req: NF-09, SC-01
internal sealed class ShellOptionsValidator : IValidateOptions<ShellOptions>
{
    private readonly IHostEnvironment _environment;

    public ShellOptionsValidator(IHostEnvironment environment)
    {
        _environment = environment;
    }

    public ValidateOptionsResult Validate(string? name, ShellOptions options)
    {
        var failures = Collect(options, _environment.IsDevelopment());
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    /// <summary>Elenco degli errori (vuoto = valida), con le cartelle note del sistema.</summary>
    public static List<string> Collect(ShellOptions options, bool isDevelopment) => Collect(options, isDevelopment, ShellPathExpander.System);

    /// <summary>Elenco degli errori (vuoto = valida). I percorsi si espandono solo con <paramref name="expander"/> (piano 051).</summary>
    public static List<string> Collect(ShellOptions options, bool isDevelopment, ShellPathExpander expander)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(expander);
        var failures = new List<string>();

        var agentPath = Expand(expander, options.AgentExecutablePath, "Shell:AgentExecutablePath", failures);
        var clientUi = Expand(expander, options.ClientUiDirectory, "Shell:ClientUiDirectory", failures);
        var media = Expand(expander, options.MediaDirectory, "Shell:MediaDirectory", failures);
        var userData = Expand(expander, options.WebView2.UserDataFolder, "Shell:WebView2:UserDataFolder", failures);

        if (string.IsNullOrWhiteSpace(options.Pipe.Name) || options.Pipe.Name.Contains('\\', StringComparison.Ordinal))
        {
            failures.Add("Shell:Pipe:Name e' obbligatorio e non puo' contenere '\\'.");
        }

        if (options.Pipe.ReconnectMilliseconds is < 100 or > 60_000)
        {
            failures.Add("Shell:Pipe:ReconnectMilliseconds deve essere tra 100 e 60000.");
        }

        if (agentPath is { Length: 0 })
        {
            // In sviluppo l'agente gira da console dalla cartella di build: la verifica del percorso si puo' omettere.
            if (!isDevelopment)
            {
                failures.Add("Shell:AgentExecutablePath e' obbligatorio fuori da Development.");
            }
        }
        else if (agentPath is not null && !Path.IsPathFullyQualified(agentPath))
        {
            failures.Add("Shell:AgentExecutablePath deve essere un percorso assoluto.");
        }

        RequireRooted(clientUi, "Shell:ClientUiDirectory", failures);
        RequireRooted(media, "Shell:MediaDirectory", failures);
        RequireRooted(userData, "Shell:WebView2:UserDataFolder", failures);

        RequireHost(options.AppHost, "Shell:AppHost", failures);
        RequireHost(options.MediaHost, "Shell:MediaHost", failures);
        if (string.Equals(options.AppHost, options.MediaHost, StringComparison.OrdinalIgnoreCase))
        {
            failures.Add("Shell:AppHost e Shell:MediaHost devono essere diversi.");
        }

        if (options.Foreground.PollMilliseconds is < 250 or > 10_000)
        {
            failures.Add("Shell:Foreground:PollMilliseconds deve essere tra 250 e 10000.");
        }

        return failures;
    }

    /// <summary>Percorso espanso, o <see langword="null"/> (errore gia' aggiunto) se contiene un segnaposto non ammesso.</summary>
    private static string? Expand(ShellPathExpander expander, string value, string key, List<string> failures)
    {
        if (expander.TryExpand(value, out var expanded))
        {
            return expanded;
        }

        failures.Add($"{key} contiene un segnaposto non ammesso (solo ProgramFiles, ProgramData e LOCALAPPDATA).");
        return null;
    }

    private static void RequireRooted(string? path, string key, List<string> failures)
    {
        if (path is null)
        {
            return;
        }

        if (path.Length == 0 || !Path.IsPathFullyQualified(path))
        {
            failures.Add($"{key} deve essere un percorso assoluto.");
        }
    }

    private static void RequireHost(string host, string key, List<string> failures)
    {
        if (string.IsNullOrWhiteSpace(host) || Uri.CheckHostName(host) != UriHostNameType.Dns || !host.Contains('.', StringComparison.Ordinal))
        {
            failures.Add($"{key} deve essere un nome DNS con almeno un punto.");
        }
    }
}
