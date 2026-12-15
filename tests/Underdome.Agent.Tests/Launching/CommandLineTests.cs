using System.Runtime.InteropServices;
using Underdome.Agent.Launching;

namespace Underdome.Agent.Tests.Launching;

// Req: AG-12 - piano 040, criterio 2: la riga di comando torna agli stessi argomenti con CommandLineToArgvW reale.
public sealed partial class CommandLineTests
{
    [Theory]
    [Trait("Req", "AG-12")]
    [InlineData(@"C:\Program Files\Underdome\Shell\Underdome.Shell.exe", new string[0])]
    [InlineData(@"C:\Giochi\gioco.exe", new[] { "-novid", "+connect 10.0.0.1" })]
    [InlineData(@"C:\a b\c.exe", new[] { "say \"ciao\"", @"C:\cartella con spazi\", @"fine\\", "" })]
    [InlineData(@"C:\x.exe", new[] { @"a\""b", @"\\server\share\", "tab\there" })]
    public void Build_RoundTripsThroughCommandLineToArgvW(string path, string[] arguments)
    {
        var line = CommandLine.Build(path, arguments);

        var parsed = Parse(line);

        Assert.Equal([path, .. arguments], parsed);
        Assert.StartsWith("\"" + path + "\"", line, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "AG-12")]
    public void Build_PathWithQuote_Throws() =>
        Assert.Throws<ArgumentException>(() => CommandLine.Build("C:\\a\".exe", (string?)null));

    private static string[] Parse(string commandLine)
    {
        var argv = CommandLineToArgvW(commandLine, out var count);
        Assert.NotEqual(IntPtr.Zero, argv);
        try
        {
            var result = new string[count];
            for (var i = 0; i < count; i++)
            {
                result[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size))!;
            }

            return result;
        }
        finally
        {
            LocalFree(argv);
        }
    }

    // Solo nel progetto di test: verifica delle regole di quoting con l'API reale.
    [LibraryImport("shell32.dll", EntryPoint = "CommandLineToArgvW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr CommandLineToArgvW(string commandLine, out int count);

    [LibraryImport("kernel32.dll", EntryPoint = "LocalFree")]
    private static partial IntPtr LocalFree(IntPtr memory);
}
