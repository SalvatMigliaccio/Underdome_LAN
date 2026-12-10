using System.Security.Cryptography;
using System.Text;
using Underdome.Server.Security;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Security;

// Req: MN-03 - segreti cifrati con DPAPI LocalMachine, legati allo scopo (piano 008, criterio 7).
// DPAPI LocalMachine non richiede privilegi di amministratore: i test usano lo stesso ambito del tablet.
public sealed class DpapiSecretProtectorTests
{
    private readonly DpapiSecretProtector _protector = new();

    [Fact]
    [Trait("Req", "MN-03")]
    public void Unprotect_SamePurpose_ReturnsOriginal()
    {
        var protectedData = _protector.Protect("ciao"u8, "a");

        var plaintext = _protector.Unprotect(protectedData, "a");

        Assert.Equal("ciao", Encoding.UTF8.GetString(plaintext));
        Assert.False(protectedData.AsSpan().IndexOf("ciao"u8) >= 0, "il testo in chiaro non deve comparire nei dati cifrati");
    }

    [Fact]
    [Trait("Req", "MN-03")]
    public void Unprotect_OtherPurpose_ThrowsCryptographicException()
    {
        var protectedData = _protector.Protect("ciao"u8, "a");

        Assert.ThrowsAny<CryptographicException>(() => _protector.Unprotect(protectedData, "b"));
    }

    [Fact]
    [Trait("Req", "MN-03")]
    public void Unprotect_TamperedByte_ThrowsCryptographicException()
    {
        var protectedData = _protector.Protect("ciao"u8, "a");
        protectedData[^5] ^= 0xFF;

        Assert.ThrowsAny<CryptographicException>(() => _protector.Unprotect(protectedData, "a"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [Trait("Req", "MN-03")]
    public void Protect_EmptyPurpose_Throws(string purpose)
        => Assert.ThrowsAny<ArgumentException>(() => _protector.Protect("ciao"u8, purpose));

    [Fact]
    [Trait("Req", "MN-03")]
    public void SecretFile_WriteThenRead_RoundTripsAndLeavesNoPlaintextOrTemporaryFile()
    {
        using var directory = new TempDirectory("secret-file");
        var path = directory.Combine("segreto.dpapi");

        SecretFile.WriteProtected(path, "segreto-in-chiaro"u8, "prova", _protector);
        SecretFile.WriteProtected(path, "segreto-in-chiaro-2"u8, "prova", _protector); // sovrascrittura atomica

        Assert.Equal("segreto-in-chiaro-2", Encoding.UTF8.GetString(SecretFile.ReadProtected(path, "prova", _protector)));
        Assert.False(File.ReadAllBytes(path).AsSpan().IndexOf("segreto"u8) >= 0);
        Assert.Equal([path], Directory.GetFiles(directory.Path));
    }
}
