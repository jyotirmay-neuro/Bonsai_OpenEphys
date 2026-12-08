using System;
using Bonsai.OEconnect.Interop;

namespace Bonsai.OEconnect.Transport;

internal static class FrameIntegrity
{
    internal static unsafe OecStatus Validate(ReadOnlySpan<byte> frame)
    {
        fixed (byte* p = frame)
            return NativeMethods.FrameValidatePayload((IntPtr)p, (UIntPtr)frame.Length);
    }
    internal static unsafe bool Seal(Span<byte> frame)
    {
        fixed (byte* p = frame)
            return NativeMethods.FrameFinalize((IntPtr)p, (UIntPtr)frame.Length) == OecStatus.Ok;
    }
}
