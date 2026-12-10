using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Persistence;

// Req: NF-09 - impostazioni lette dal database, nessun valore predefinito nel codice (criterio 9).
public sealed class SettingsStoreTests : IAsyncLifetime
{
    private TestDatabase _database = null!;

    public async ValueTask InitializeAsync()
    {
        _database = await TestDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = _database.CreateContext();
        db.Settings.AddRange(
            new Setting { Key = "Int", Value = "42", UpdatedAt = TestData.T0 },
            new Setting { Key = "Bool", Value = "true", UpdatedAt = TestData.T0 },
            new Setting { Key = "Text", Value = "ciao", UpdatedAt = TestData.T0 });
        await db.SaveChangesAsync();
    }

    public async ValueTask DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    [Trait("Req", "NF-09")]
    public async Task GetIntAsync_MissingKey_ThrowsNamingTheKey()
    {
        await using var db = _database.CreateContext();
        var store = new SettingsStore(db);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => store.GetIntAsync("Nope", TestContext.Current.CancellationToken));

        Assert.Contains("Nope", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public async Task Getters_ExistingKeys_ReturnTypedValues()
    {
        await using var db = _database.CreateContext();
        var store = new SettingsStore(db);
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal(42, await store.GetIntAsync("Int", ct));
        Assert.True(await store.GetBoolAsync("Bool", ct));
        Assert.Equal("ciao", await store.GetStringAsync("Text", ct));
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public async Task Getters_ValueNotConvertible_ThrowNamingTheKey()
    {
        await using var db = _database.CreateContext();
        var store = new SettingsStore(db);
        var ct = TestContext.Current.CancellationToken;

        var notInt = await Assert.ThrowsAsync<InvalidOperationException>(() => store.GetIntAsync("Text", ct));
        var notBool = await Assert.ThrowsAsync<InvalidOperationException>(() => store.GetBoolAsync("Int", ct));

        Assert.Contains("Text", notInt.Message, StringComparison.Ordinal);
        Assert.Contains("Int", notBool.Message, StringComparison.Ordinal);
    }
}
