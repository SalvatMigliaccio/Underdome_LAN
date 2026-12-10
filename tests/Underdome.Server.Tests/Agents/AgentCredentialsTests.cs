using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Underdome.Server.Agents;

namespace Underdome.Server.Tests.Agents;

// Req: SC-13 - token da 256 bit, codici Crockford Base32 e normalizzazione (piano 010, par. 5.2, caso 2 bis).
// Req: WL-01 - formati del MAC accettati (par. 5.3).
public sealed partial class AgentCredentialsTests
{
    [Theory]
    [Trait("Req", "SC-13")]
    [InlineData("abcd-efgh", "ABCDEFGH")]
    [InlineData("ABCDEFGH", "ABCDEFGH")]
    [InlineData(" abcd efgh ", "ABCDEFGH")]
    [InlineData("0O1IL-ABC", "00111ABC")]
    [InlineData("o0il-1234", "00111234")]
    public void NormalizeEnrollmentCode_ValidInput_MapsToAlphabet(string input, string expected)
        => Assert.Equal(expected, AgentCredentials.NormalizeEnrollmentCode(input));

    [Theory]
    [Trait("Req", "SC-13")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0O1IL")]
    [InlineData("ABCD-EFGU")]
    [InlineData("ABCD-EFGHJ")]
    [InlineData("ABCD_EFGH")]
    [InlineData("ABCD-EFG!")]
    public void NormalizeEnrollmentCode_InvalidInput_ReturnsNull(string? input)
        => Assert.Null(AgentCredentials.NormalizeEnrollmentCode(input));

    [Fact]
    [Trait("Req", "SC-13")]
    public void CrockfordAlphabet_Has32SymbolsWithoutILOU()
    {
        Assert.Equal(32, AgentCredentials.CrockfordAlphabet.Distinct().Count());
        Assert.DoesNotContain(AgentCredentials.CrockfordAlphabet, c => c is 'I' or 'L' or 'O' or 'U');
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public void CreateEnrollmentCode_IsFormattedAndNormalizesToItself()
    {
        for (var i = 0; i < 200; i++)
        {
            var code = AgentCredentials.CreateEnrollmentCode();
            Assert.Matches(CodePattern(), code);
            Assert.Equal(code.Replace("-", string.Empty, StringComparison.Ordinal), AgentCredentials.NormalizeEnrollmentCode(code));
        }
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public void CreateToken_Is256BitBase64UrlWithoutPadding()
    {
        var token = AgentCredentials.CreateToken();

        Assert.Equal(43, token.Length);
        Assert.DoesNotContain('=', token);
        Assert.Equal(32, Base64Url.DecodeFromChars(token).Length);
        Assert.NotEqual(token, AgentCredentials.CreateToken());
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public void HashToken_IsLowercaseHexSha256()
    {
        var token = AgentCredentials.CreateToken();
        var expected = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

        Assert.Equal(expected, AgentCredentials.HashToken(token));
        Assert.Matches("^[0-9a-f]{64}$", AgentCredentials.HashToken(token));
    }

    [Theory]
    [Trait("Req", "WL-01")]
    [InlineData("aa:bb:cc:dd:ee:ff", "AA-BB-CC-DD-EE-FF")]
    [InlineData("AA-BB-CC-DD-EE-FF", "AA-BB-CC-DD-EE-FF")]
    [InlineData("aabbccddeeff", "AA-BB-CC-DD-EE-FF")]
    [InlineData("02-00-00-00-00-01", "02-00-00-00-00-01")]
    public void TryNormalizeMac_ValidUnicast_Normalizes(string input, string expected)
    {
        Assert.True(NetworkFormats.TryNormalizeMac(input, out var normalized));
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [Trait("Req", "WL-01")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("00-00-00-00-00-00")]
    [InlineData("FF-FF-FF-FF-FF-FF")]
    [InlineData("01-00-5E-00-00-01")]
    [InlineData("AA-BB:CC-DD-EE-FF")]
    [InlineData("AA-BB-CC-DD-EE")]
    [InlineData("GG-BB-CC-DD-EE-FF")]
    [InlineData("AABBCCDDEEFF00")]
    public void TryNormalizeMac_InvalidOrMulticast_IsRejected(string? input)
        => Assert.False(NetworkFormats.TryNormalizeMac(input, out _));

    [Theory]
    [Trait("Req", "SC-13")]
    [Trait("Req", "NF-06")]
    [InlineData("1.0")]
    [InlineData("fake-agent-0.1")]
    [InlineData("2026.12.10+sha_1a2b")]
    public void IsValidAgentVersion_ValidAsciiTokens_ReturnsTrue(string version)
        => Assert.True(NetworkFormats.IsValidAgentVersion(version));

    [Theory]
    [Trait("Req", "SC-13")]
    [Trait("Req", "NF-06")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("1.0 beta")]
    [InlineData("1.0\r\ninjected")]
    [InlineData("\u001b[31m1.0")]
    [InlineData("1.0\t")]
    [InlineData("versione-è")]
    [InlineData("123456789012345678901234567890123")]
    public void IsValidAgentVersion_ControlAnsiWhitespaceOrTooLong_ReturnsFalse(string? version)
        => Assert.False(NetworkFormats.IsValidAgentVersion(version));

    [GeneratedRegex("^[0-9A-HJKMNP-TV-Z]{4}-[0-9A-HJKMNP-TV-Z]{4}$")]
    private static partial Regex CodePattern();
}
