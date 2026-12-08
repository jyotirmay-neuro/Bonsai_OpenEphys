using System;
using System.Runtime.InteropServices;
using Bonsai.OEconnect.Interop;

namespace Bonsai.OEconnect.Transport;

internal sealed class ShmemClient : ITransportClient, IWaitableTransportClient
{
    private IntPtr _shm = IntPtr.Zero;
    private IntPtr _mapped = IntPtr.Zero;
    private UIntPtr _mappedSize = UIntPtr.Zero;
    private IntPtr _dataRing = IntPtr.Zero;
    private IntPtr _cmdRing  = IntPtr.Zero;
    private IntPtr _ackRing  = IntPtr.Zero;
    private IntPtr _regionHeader = IntPtr.Zero;
    private readonly object _gate = new();
    private IntPtr _wakeup;
    private int _waiters;
    private byte[]? _lastData;
    private byte[]? _lastAck;

    /// <summary>Never raised: a mapped region has no connection to lose.</summary>
    public event EventHandler<string>? ConnectionLost { add { } remove { } }

    public string Name => "SharedMem";
    public bool IsConnected { get { lock (_gate) return _shm != IntPtr.Zero; } }

    public ulong ProducerHeartbeatNs
    {
        get
        {
            lock (_gate)
            {
                if (_regionHeader == IntPtr.Zero) return 0;
                return NativeMethods.RegionGetHeartbeat(_regionHeader);
            }
        }
    }

    public bool Start(string endpoint)
    {
        lock (_gate) return StartLocked(endpoint);
    }

    private bool StartLocked(string endpoint)
    {
        Stop();
        const string scheme = "shm://";
        var shmName = endpoint.StartsWith(scheme, StringComparison.Ordinal)
            ? endpoint.Substring(scheme.Length)
            : endpoint;
        /* Map the WHOLE existing region (expectedSize = 0) rather than assuming
         * the default geometry — the producer's editor may have reconfigured
         * slot sizing (spec §4.7). RegionOpen then validates magic/version and
         * that the header's advertised layout actually fits what we mapped,
         * so a stale/hostile region can't hand us out-of-bounds ring offsets. */
        var rc = NativeMethods.ShmOpen(shmName, UIntPtr.Zero, out _shm, out _mapped, out _mappedSize);
        if (rc != OecStatus.Ok) return false;
        if (NativeMethods.RegionOpen(_mapped, _mappedSize, out _regionHeader) != OecStatus.Ok) { Stop(); return false; }
        if (NativeMethods.RingbufAttach(_mapped, 0, out _dataRing) != OecStatus.Ok) { Stop(); return false; }
        if (NativeMethods.RingbufAttach(_mapped, 1, out _cmdRing)  != OecStatus.Ok) { Stop(); return false; }
        if (NativeMethods.RingbufAttach(_mapped, 2, out _ackRing)  != OecStatus.Ok) { Stop(); return false; }
        // Optional wakeup supports old producers; timed fallback still checks rings.
        NativeMethods.WakeupOpen(shmName, 1, out _wakeup);
        return true;
    }

    public void Stop()
    {
        lock (_gate) StopLocked();
    }

    private void StopLocked()
    {
        if (_wakeup != IntPtr.Zero) NativeMethods.WakeupCancel(_wakeup);
        while (_waiters != 0) System.Threading.Monitor.Wait(_gate);
        if (_wakeup != IntPtr.Zero) { NativeMethods.WakeupClose(_wakeup); _wakeup = IntPtr.Zero; }
        _lastData = _lastAck = null;
        _pendingSlots = 0;
        if (_dataRing != IntPtr.Zero) { NativeMethods.RingbufDetach(_dataRing); _dataRing = IntPtr.Zero; }
        if (_cmdRing  != IntPtr.Zero) { NativeMethods.RingbufDetach(_cmdRing);  _cmdRing  = IntPtr.Zero; }
        if (_ackRing  != IntPtr.Zero) { NativeMethods.RingbufDetach(_ackRing);  _ackRing  = IntPtr.Zero; }
        if (_shm != IntPtr.Zero)      { NativeMethods.ShmClose(_shm);            _shm = IntPtr.Zero; }
        _mapped = IntPtr.Zero; _mappedSize = UIntPtr.Zero; _regionHeader = IntPtr.Zero;
    }

    /* Slots consumed by the last PeekData(); 1 for an ordinary frame, more for a
     * BIT_CONTINUATION span. Reset by ConsumeData(). */
    private ulong _pendingSlots = 1;

    /// <summary>
    /// Returns one whole frame. A frame larger than a slot spans consecutive slots
    /// with BIT_CONTINUATION set (spec §4.3); this stitches them into a contiguous
    /// buffer so the rest of the stack never sees a fragment. Returns empty until
    /// every slot of the span is published — a partially-written span must never be
    /// parsed.
    /// </summary>
    public unsafe ReadOnlySpan<byte> PeekData()
    {
        lock (_gate)
        {
            if (_lastData != null) return _lastData;
            if (_dataRing == IntPtr.Zero) return default;
            var ptr = NativeMethods.RingbufPeek(_dataRing, out uint slotSize);
            if (ptr == IntPtr.Zero || slotSize > int.MaxValue) return default;
            _pendingSlots = 1;
            long total = slotSize;
            ulong slots = 1;
            if (slotSize >= sizeof(OecFrameHeader))
            {
                var h = *(OecFrameHeader*)ptr;
                if (NativeMethods.FrameValidate(in h) == OecStatus.Ok)
                {
                    long declared = sizeof(OecFrameHeader) + (long)h.PayloadLen;
                    if (declared <= slotSize) total = declared;
                    else if ((h.Flags & OecFlags.Continuation) != 0)
                    {
                        slots = (ulong)((declared + slotSize - 1) / slotSize);
                        if (slots > OecFlags.MaxContinuationSlots || declared > int.MaxValue)
                        {
                            // Yield the bounded first slot so Session can count/reject it.
                            slots = 1;
                        }
                        else
                        {
                            if (NativeMethods.RingbufAvailable(_dataRing) < slots) return default;
                            total = declared;
                        }
                    }
                }
            }
            // Never return mapped pointers: Stop may unmap immediately after this lock.
            var copy = new byte[(int)total];
            int copied = 0;
            for (ulong i = 0; i < slots; ++i)
            {
                var part = NativeMethods.RingbufPeekAt(_dataRing, i, out uint size);
                if (part == IntPtr.Zero || size > int.MaxValue) return default;
                int chunk = Math.Min(copy.Length - copied, (int)size);
                new ReadOnlySpan<byte>(part.ToPointer(), chunk).CopyTo(copy.AsSpan(copied));
                copied += chunk;
            }
            _pendingSlots = slots;
            _lastData = copy;
            return copy;
        }
    }

    public void ConsumeData()
    {
        lock (_gate)
        {
            if (_dataRing != IntPtr.Zero && _lastData != null)
                NativeMethods.RingbufConsumeN(_dataRing, _pendingSlots);
            _lastData = null;
            _pendingSlots = 0;
        }
    }

    public unsafe ReadOnlySpan<byte> PeekAck()
    {
        lock (_gate)
        {
            if (_lastAck != null) return _lastAck;
            if (_ackRing == IntPtr.Zero) return default;
            var ptr = NativeMethods.RingbufPeek(_ackRing, out uint size);
            if (ptr == IntPtr.Zero || size > int.MaxValue) return default;
            int length = (int)size;
            if (size >= sizeof(OecFrameHeader))
            {
                var h = *(OecFrameHeader*)ptr;
                if (h.PayloadLen <= size - sizeof(OecFrameHeader))
                    length = sizeof(OecFrameHeader) + (int)h.PayloadLen;
            }
            _lastAck = new byte[length];
            new ReadOnlySpan<byte>(ptr.ToPointer(), length).CopyTo(_lastAck);
            return _lastAck;
        }
    }
    public void ConsumeAck()
    {
        lock (_gate)
        {
            if (_ackRing != IntPtr.Zero && _lastAck != null) NativeMethods.RingbufConsume(_ackRing);
            _lastAck = null;
        }
    }

    public bool WaitForData(int timeoutMilliseconds)
    {
        if (timeoutMilliseconds < 0) throw new ArgumentOutOfRangeException(nameof(timeoutMilliseconds));
        IntPtr wakeup;
        lock (_gate)
        {
            if (_dataRing == IntPtr.Zero) return false;
            if (_lastData != null || _lastAck != null || NativeMethods.RingbufAvailable(_dataRing) > 0 ||
                NativeMethods.RingbufAvailable(_ackRing) > 0) return true;
            wakeup = _wakeup;
            ++_waiters;
        }
        try {
            int bounded = Math.Min(timeoutMilliseconds, 50);
            if (wakeup != IntPtr.Zero) return NativeMethods.WakeupWait(wakeup, bounded) > 0;
            System.Threading.Thread.Sleep(bounded);
            return false;
        } finally {
            lock (_gate) { --_waiters; System.Threading.Monitor.PulseAll(_gate); }
        }
    }

    public bool PostCmd(ReadOnlySpan<byte> frameBytes)
    {
        /* The cmd ring is single-producer, but several operators (SetTtl,
         * StartRecording, ...) share one Session and post from different Rx
         * threads. Without this lock two threads acquire the same slot and both
         * publish, corrupting the ring. Spec §5.5: one command in flight at a
         * time per Bonsai instance. */
        lock (_gate)
        {
            if (_cmdRing == IntPtr.Zero || FrameIntegrity.Validate(frameBytes) != OecStatus.Ok) return false;
            var slot = NativeMethods.RingbufAcquire(_cmdRing, 0, out uint cap);
            if (slot == IntPtr.Zero || cap < frameBytes.Length) return false;
            unsafe
            {
                var dst = new Span<byte>(slot.ToPointer(), (int)cap);
                frameBytes.CopyTo(dst);
                if (!FrameIntegrity.Seal(dst.Slice(0, frameBytes.Length))) return false;
            }
            NativeMethods.RingbufPublish(_cmdRing);
            return true;
        }
    }

    public void Dispose() => Stop();
}
