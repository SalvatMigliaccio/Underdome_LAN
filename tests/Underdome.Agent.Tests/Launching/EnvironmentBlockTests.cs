using System.Runtime.InteropServices;
using Underdome.Agent.Interop;
using Underdome.Agent.Launching;

namespace Underdome.Agent.Tests.Launching;

// Req: AG-12, SC-01 - piano 051, par. 5.1: lettura del blocco nativo restituito da CreateEnvironmentBlock.
public sealed class EnvironmentBlockTests
{
    [Fact]
    [Trait("Req", "AG-12")]
    public void Read_NativeBlock_ParsesAndRoundTripsThroughToNativeBlock()
    {
        const string native = "=C:=C:\\\0ALLUSERSPROFILE=C:\\ProgramData\0Path=C:\\Windows;C:\\x\0USERNAME=Cliente\0VUOTA=\0\0";
        var memory = Marshal.StringToHGlobalUni(native);
        try
        {
            var variables = EnvironmentBlock.Read(memory);

            Assert.Equal(
                [new("=C:", @"C:\"), new("ALLUSERSPROFILE", @"C:\ProgramData"), new("Path", @"C:\Windows;C:\x"), new("USERNAME", "Cliente"), new("VUOTA", string.Empty)],
                variables);
            Assert.Equal(native, new string(ChildEnvironment.ToNativeBlock(variables)));
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }
    }

    [Fact]
    [Trait("Req", "AG-12")]
    public void Read_EmptyBlock_NoVariables()
    {
        var memory = Marshal.StringToHGlobalUni("\0\0");
        try
        {
            Assert.Empty(EnvironmentBlock.Read(memory));
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }
    }

    [Fact]
    [Trait("Req", "AG-12")]
    public void Read_WithoutDoubleNullWithinLimit_Rejected()
    {
        // Blocco di 1 MB senza alcuno zero: la lettura si ferma al limite e non va oltre la memoria allocata.
        var bytes = Enumerable.Repeat((byte)0x41, EnvironmentBlock.MaxBytes).ToArray();
        var memory = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, memory, bytes.Length);
            Assert.Throws<InvalidDataException>(() => EnvironmentBlock.Read(memory));
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }
    }

    [Fact]
    [Trait("Req", "AG-12")]
    public void Read_NullPointer_Rejected() =>
        Assert.Throws<InvalidDataException>(() => EnvironmentBlock.Read(IntPtr.Zero));
}
