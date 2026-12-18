namespace Underdome.Shell.Tests.Support;

/// <summary>Test che cambiano l'ambiente del processo (piano 051): mai in parallelo con altri.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessEnvironmentGroup
{
    public const string Name = "ProcessEnvironment";
}

/// <summary>Imposta variabili d'ambiente del processo e le ripristina alla fine.</summary>
internal sealed class ProcessVariables : IDisposable
{
    private readonly Dictionary<string, string?> _previous = new(StringComparer.OrdinalIgnoreCase);

    public ProcessVariables(params (string Name, string? Value)[] variables)
    {
        foreach (var (name, value) in variables)
        {
            _previous[name] = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, value);
        }
    }

    public void Dispose()
    {
        foreach (var (name, value) in _previous)
        {
            Environment.SetEnvironmentVariable(name, value);
        }
    }
}
