using System.Text;
using Underdome.Server.Catalog;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Panel;

// Req: PN-10, FE-11, NF-09 - parser puro magic-byte PNG/JPEG/WebP e validazione opzioni Catalog (piano 019, criterio 3).
public sealed class ImageInspectorTests
{
    [Fact]
    [Trait("Req", "PN-10")]
    [Trait("Req", "FE-11")]
    public void Inspect_ValidPng_ReturnsExactDimensionsAndMime()
    {
        var png = TestImageFactory.CreatePng(600, 900);

        var result = ImageInspector.Inspect(png, 4096);

        Assert.True(result.IsValid);
        Assert.NotNull(result.Metadata);
        Assert.Equal("image/png", result.Metadata.ContentType);
        Assert.Equal(".png", result.Metadata.Extension);
        Assert.Equal(600, result.Metadata.Width);
        Assert.Equal(900, result.Metadata.Height);
    }

    [Theory]
    [InlineData(0xC0)] // SOF0 baseline
    [InlineData(0xC2)] // SOF2 progressive
    [Trait("Req", "PN-10")]
    [Trait("Req", "FE-11")]
    public void Inspect_ValidJpeg_ReturnsExactDimensionsAndMime(byte sofMarker)
    {
        var jpeg = TestImageFactory.CreateJpeg(1920, 1080, sofMarker);

        var result = ImageInspector.Inspect(jpeg, 4096);

        Assert.True(result.IsValid);
        Assert.NotNull(result.Metadata);
        Assert.Equal("image/jpeg", result.Metadata.ContentType);
        Assert.Equal(".jpg", result.Metadata.Extension);
        Assert.Equal(1920, result.Metadata.Width);
        Assert.Equal(1080, result.Metadata.Height);
    }

    [Fact]
    [Trait("Req", "PN-10")]
    [Trait("Req", "FE-11")]
    public void Inspect_ValidWebpVariants_ReturnExactDimensionsAndMime()
    {
        var vp8 = ImageInspector.Inspect(TestImageFactory.CreateWebpVp8(512, 512), 4096);
        var vp8l = ImageInspector.Inspect(TestImageFactory.CreateWebpVp8L(800, 600), 4096);
        var vp8x = ImageInspector.Inspect(TestImageFactory.CreateWebpVp8X(1280, 720), 4096);

        Assert.True(vp8.IsValid);
        Assert.Equal(("image/webp", ".webp", 512, 512), (vp8.Metadata!.ContentType, vp8.Metadata.Extension, vp8.Metadata.Width, vp8.Metadata.Height));

        Assert.True(vp8l.IsValid);
        Assert.Equal(("image/webp", ".webp", 800, 600), (vp8l.Metadata!.ContentType, vp8l.Metadata.Extension, vp8l.Metadata.Width, vp8l.Metadata.Height));

        Assert.True(vp8x.IsValid);
        Assert.Equal(("image/webp", ".webp", 1280, 720), (vp8x.Metadata!.ContentType, vp8x.Metadata.Extension, vp8x.Metadata.Width, vp8x.Metadata.Height));
    }

    [Fact]
    [Trait("Req", "PN-10")]
    [Trait("Req", "FE-11")]
    public void Inspect_RejectsSvgHtmlExeGifAndTruncatedFiles()
    {
        var svg = Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg'><script>alert(1)</script></svg>");
        var html = Encoding.UTF8.GetBytes("<!doctype html><html><body>hi</body></html>");
        var exe = new byte[] { 0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00 };
        var gif = Encoding.ASCII.GetBytes("GIF89a\x01\x00\x01\x00\x00\x00\x00;");
        var truncatedPng = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00 };
        var truncatedPng24 = TestImageFactory.CreatePng(100, 100)[..24];
        var badIhdrLengthPng = TestImageFactory.CreatePng(100, 100);
        badIhdrLengthPng[11] = 14; // IHDR deve avere lunghezza esatta 13
        var truncatedJpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10 };

        Assert.False(ImageInspector.Inspect([], 4096).IsValid);
        Assert.False(ImageInspector.Inspect(svg, 4096).IsValid);
        Assert.False(ImageInspector.Inspect(html, 4096).IsValid);
        Assert.False(ImageInspector.Inspect(exe, 4096).IsValid);
        Assert.False(ImageInspector.Inspect(gif, 4096).IsValid);
        Assert.False(ImageInspector.Inspect(truncatedPng, 4096).IsValid);
        Assert.False(ImageInspector.Inspect(truncatedPng24, 4096).IsValid);
        Assert.False(ImageInspector.Inspect(badIhdrLengthPng, 4096).IsValid);
        Assert.False(ImageInspector.Inspect(truncatedJpeg, 4096).IsValid);
    }

    [Fact]
    [Trait("Req", "PN-10")]
    [Trait("Req", "FE-11")]
    public void Inspect_RejectsDimensionsExceedingMaximum()
    {
        var tooWide = TestImageFactory.CreatePng(4097, 100);
        var tooTall = TestImageFactory.CreatePng(100, 4097);
        var zero = TestImageFactory.CreatePng(0, 100);

        Assert.False(ImageInspector.Inspect(tooWide, 4096).IsValid);
        Assert.False(ImageInspector.Inspect(tooTall, 4096).IsValid);
        Assert.False(ImageInspector.Inspect(zero, 4096).IsValid);
    }

    [Fact]
    [Trait("Req", "NF-09")]
    public async Task Startup_InvalidCatalogOptions_FailsWithEventId1002()
    {
        await using var factory = new UnderdomeServerFactory().WithSettings(new Dictionary<string, string?>
        {
            ["Catalog:MaxMediaBytes"] = "10",
            ["Catalog:MaxImageDimensionPx"] = "0",
        });

        var ex = Assert.Throws<HostStartupFailedException>(() => factory.Services);
        Assert.Contains(ex.Records, r => r.Id.Id == 1002);
    }

    [Theory]
    [InlineData("keys")]
    [InlineData("certs")]
    [InlineData("db")]
    [InlineData(".")]
    [Trait("Req", "SC-13")]
    [Trait("Req", "NF-09")]
    public async Task Startup_MediaDirectoryOverlappingProtectedPaths_FailsWithEventId1002(string mediaDir)
    {
        await using var factory = new UnderdomeServerFactory().WithSettings(new Dictionary<string, string?>
        {
            ["Catalog:MediaDirectory"] = mediaDir,
        });

        var ex = Assert.Throws<HostStartupFailedException>(() => factory.Services);
        Assert.Contains(ex.Records, r => r.Id.Id == 1002);
    }
}
