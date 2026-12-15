using Microsoft.Win32.SafeHandles;

namespace Underdome.Agent.Interop;

/// <summary>Handle del kernel (processo, token) chiuso con <c>CloseHandle</c> (piano 040, par. 5.5: tutti gli handle in <c>SafeHandle</c>).</summary>
internal sealed class SafeKernelHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public SafeKernelHandle()
        : base(ownsHandle: true)
    {
    }

    internal SafeKernelHandle(IntPtr existing)
        : base(ownsHandle: true)
    {
        SetHandle(existing);
    }

    protected override bool ReleaseHandle() => Kernel32.CloseHandle(handle);
}
