namespace Underdome.Server.Tests;

// Req: D-03 - server e client non si referenziano mai (docs/04-progettazione-tecnica.md par. 1).
public sealed class ArchitectureTests
{
    [Fact]
    [Trait("Req", "D-03")]
    public void ServerAssembly_References_NoClientAssembly()
    {
        var violations = typeof(Program).Assembly
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .Where(name => name.StartsWith("Underdome.Agent", StringComparison.Ordinal)
                        || name.StartsWith("Underdome.Shell", StringComparison.Ordinal))
            .ToList();

        Assert.Empty(violations);
    }
}
