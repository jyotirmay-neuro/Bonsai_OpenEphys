using System;
using System.Runtime.InteropServices;
using System.Threading;
using Bonsai.OEconnect.Interop;
using Bonsai.OEconnect.Transport;

namespace Bonsai.OEconnect.Sessions;

internal static class CmdSender
{
    private static int _cookieCounter = 1;

    public static uint NextCookie() => (uint)Interlocked.Increment(ref _cookieCounter);

    /// <summary>Builds a CMD frame: header + {cmd_id, cookie, body...}.</summary>
    public static byte[] BuildCmd(ushort cmdId, uint cookie, ReadOnlySpan<byte> body)
    {
        if (body.Length > 4096 - 38)
            throw new ArgumentException("Command exceeds the 4096-byte control slot", nameof(body));
        int hdr = Marshal.SizeOf<OecFrameHeader>();
        int payload = 6 + body.Length;          /* cmd_id_u16 + cookie_u32 + body */
        var buf = new byte[hdr + payload];
        unsafe
        {
            fixed (byte* p = buf)
            {
                OecFrameHeader* fh = (OecFrameHeader*)p;
                NativeMethods.FrameInit(ref *fh, OecStreams.Cmd, (uint)payload, 0, 0, 0);
                byte* b = p + hdr;
                *(ushort*)(b + 0) = cmdId;
                *(uint*)  (b + 2) = cookie;
                body.CopyTo(new Span<byte>(b + 6, body.Length));
            }
        }
        return buf;
    }

    public static bool SendSetTtl(ITransportClient t, byte line, bool high, out uint cookie)
    {
        cookie = NextCookie();
        Span<byte> body = stackalloc byte[2] { line, (byte)(high ? 1 : 0) };
        var frame = BuildCmd(OecCmds.SetTtl, cookie, body);
        return t.PostCmd(frame);
    }

    public static bool SendPulseTtl(ITransportClient t, byte line, bool high, uint widthMicros, out uint cookie)
    {
        cookie = NextCookie();
        Span<byte> body = stackalloc byte[6];
        body[0] = line;
        body[1] = (byte)(high ? 1 : 0);
        /* Little-endian uint32 width — written byte-by-byte for cross-target safety. */
        body[2] = (byte)(widthMicros & 0xFF);
        body[3] = (byte)((widthMicros >> 8) & 0xFF);
        body[4] = (byte)((widthMicros >> 16) & 0xFF);
        body[5] = (byte)((widthMicros >> 24) & 0xFF);
        var frame = BuildCmd(OecCmds.PulseTtl, cookie, body);
        return t.PostCmd(frame);
    }

    public static bool SendStartRecord(ITransportClient t, string directory, string prefix, out uint cookie)
    {
        cookie = NextCookie();
        return t.PostCmd(BuildCmd(OecCmds.StartRecord, cookie, StartRecordArguments(directory, prefix)));
    }

    internal static byte[] StartRecordArguments(string directory, string prefix)
    {
        if (directory == null || prefix == null) throw new ArgumentNullException();
        if (directory.IndexOf('\0') >= 0 || prefix.IndexOf('\0') >= 0)
            throw new ArgumentException("Recording names cannot contain NUL characters");
        var dirBytes = System.Text.Encoding.UTF8.GetBytes(directory);
        var preBytes = System.Text.Encoding.UTF8.GetBytes(prefix);
        if (dirBytes.Length > ushort.MaxValue || preBytes.Length > ushort.MaxValue ||
            dirBytes.Length + preBytes.Length + 4 > 4096 - 38)
            throw new ArgumentException("Recording names exceed the command slot capacity");
        var body = new byte[dirBytes.Length + preBytes.Length + 4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(body, (ushort)dirBytes.Length);
        dirBytes.CopyTo(body, 2);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2 + dirBytes.Length), (ushort)preBytes.Length);
        preBytes.CopyTo(body, 4 + dirBytes.Length);
        return body;
    }

    internal static byte[] PulseArguments(byte line, bool high, uint width)
    {
        if (width == 0) throw new ArgumentOutOfRangeException(nameof(width));
        var body = new byte[6];
        body[0] = line; body[1] = high ? (byte)1 : (byte)0;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2), width);
        return body;
    }

    public static bool SendStopRecord(ITransportClient t, out uint cookie)
    {
        cookie = NextCookie();
        return t.PostCmd(BuildCmd(OecCmds.StopRecord, cookie, ReadOnlySpan<byte>.Empty));
    }
}
