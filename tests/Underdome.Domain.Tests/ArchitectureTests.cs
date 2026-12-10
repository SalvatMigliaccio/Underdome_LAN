using System.Reflection;

namespace Underdome.Domain.Tests;

// Req: D-03 - Domain e Contracts non dipendono da infrastruttura ne' da altri lati
// (docs/04-progettazione-tecnica.md par. 1).
public sealed class ArchitectureTests
{
    private static readonly string[] ForbiddenForDomain =
    [
        "Underdome.Server",
        "Underdome.Agent",
        "Underdome.Shell",
        "Microsoft.AspNetCore",
        "Microsoft.EntityFrameworkCore",
        "Microsoft.Extensions.Hosting",
    ];

    [Fact]
    [Trait("Req", "D-03")]
    public void DomainAssembly_References_OnlyContractsAndFramework()
    {
        var referenced = ReferencedNames(typeof(AssemblyMarker).Assembly);

        var violations = referenced
            .Where(name => ForbiddenForDomain.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal)))
            .ToList();

        Assert.Empty(violations);
    }

    [Fact]
    [Trait("Req", "D-03")]
    public void ContractsAssembly_References_NoUnderdomeAssembly()
    {
        var referenced = ReferencedNames(typeof(Underdome.Contracts.AssemblyMarker).Assembly);

        var violations = referenced
            .Where(name => name.StartsWith("Underdome.", StringComparison.Ordinal))
            .ToList();

        Assert.Empty(violations);
    }

    private static List<string> ReferencedNames(Assembly assembly) =>
        assembly.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToList();
}
