using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reactive.Subjects;
using System.Threading;
using System.Threading.Tasks;
using Bonsai.OEconnect.Data;
using Bonsai.OEconnect.Interop;
using Bonsai.OEconnect.Transport;

namespace Bonsai.OEconnect.Sessions;

public sealed partial class Session : IDisposable
{
    private readonly object _lock = new();
    private int _refCount;
    private CancellationTokenSource? _cts;
    private Thread? _reader;
    private readonly IntPtr _drift = NativeMethods.DriftCreate();

    /* Clock anchor for QPC->wall-time conversion. Populated from the first
     * SYNC frame: (qpcAnchor ticks) mapped to (utcAnchor) at Bonsai's clock,
     * with qpcFreq to scale ticks->seconds. Guarded by _clockLock. */
    private readonly object _clockLock = new();
    private bool           _haveAnchor;
    private ulong          _qpcAnchor;
    private ulong          _qpcFreq;
    private DateTimeOffset _utcAnchor;
    private int            _driftPoints;

    /* Pending command completions keyed by cookie (shmem async-ack path). */
    private readonly ConcurrentDictionary<uint, TaskCompletionSource<ushort>> _pendingAcks = new();

    public readonly Subject<RawBlock>      RawSubject      = new();
    public readonly Subject<RawBlock>      FilteredSubject = new();
    public readonly Subject<SpikeEvent>    SpikeSubject    = new();
    public readonly Subject<TtlEvent>      TtlSubject      = new();
    public readonly Subject<SyncPoint>     SyncSubject     = new();
    public readonly Subject<SessionStatus> StatusSubject   = new();

    public ITransportClient Transport { get; }
    public string Endpoint { get; }

    public long FrameCount;
    public long DropCount;
    /// <summary>Frames rejected by magic/version validation (spec §2.6).</summary>
    public long InvalidFrameCount;

    private bool _versionMismatchRaised;
    private bool _badMagicLogged;

    /// <summary>Times the drift window was reset for divergence (spec §2.5).</summary>
    public long DriftResetCount;

    /* Latest stream table from SYNC (spec §3.1). Replaced wholesale, never mutated,
     * so readers on other threads always see a coherent array. */
    private StreamMeta[] _streams = Array.Empty<StreamMeta>();

    /// <summary>
    /// Geometry of each DataStream the producer advertises, indexed by
    /// <see cref="StreamMeta.SourceId"/>. Empty until the first SYNC frame (~1 s).
    /// </summary>
    public ReadOnlyMemory<StreamMeta> Streams => Volatile.Read(ref _streams);

    /* HELLO negotiation state (spec v1.1 §8). */
    public ushort RemoteMajor;
    public ushort RemoteMinor;
    public uint   RemotePluginVer;
    public uint   RemoteLibVer;
    public bool   Negotiated;
    private readonly DateTime _startedAt = DateTime.UtcNow;
    private bool _v10FallbackLogged;

    public Session(ITransportClient transport, string endpoint)
    {
        Transport = transport;
        Endpoint = endpoint;
        /* Spec §5.6: a control-channel disconnect must reach the workflow. */
        Transport.ConnectionLost += OnTransportConnectionLost;
    }

    private void OnTransportConnectionLost(object? sender, string reason)
    {
        Interlocked.CompareExchange(ref _transportFailure, reason, null);
    }

    public void AddRef() => Interlocked.Increment(ref _refCount);

    public int Release() => Interlocked.Decrement(ref _refCount);

    public void StartReader()
    {
        _cts = new CancellationTokenSource();
        _reader = new Thread(() => ReaderLoop(_cts.Token))
        {
            IsBackground = true,
            Name = "OEconnect-reader"
        };
        _reader.Start();
    }

    private unsafe void ReaderLoop(CancellationToken ct)
    {
        /* Briefly spin, then wait on a cross-process notification when available.
         * The bounded wait also services partial batches and legacy producers. */
        int idle = 0;
        long nextHeartbeatCheck = 0;
        try {
        while (!ct.IsCancellationRequested)
        {
            var failure = Volatile.Read(ref _transportFailure);
            if (failure != null)
                throw new OpenEphysConnectionException(Transport.Name, Endpoint, DropCount, failure);
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (now >= nextHeartbeatCheck)
            {
                nextHeartbeatCheck = now + System.Diagnostics.Stopwatch.Frequency / 10;
                if (!SessionRegistry.IsProducerAlive(Transport))
                    throw new OpenEphysConnectionException(Transport.Name, Endpoint, DropCount,
                        "Producer heartbeat stopped; the shared-memory session is no longer live");
            }
            CheckV10Fallback();
            DrainAcks();

            var span = Transport.PeekData();
            if (span.IsEmpty)
            {
                if (++idle < 2000) Thread.SpinWait(64);
                else if (Transport is IWaitableTransportClient waitable) waitable.WaitForData(10);
                else Thread.Sleep(1);
                continue;
            }
            idle = 0;

            if (span.Length < sizeof(OecFrameHeader)) { Transport.ConsumeData(); continue; }
            fixed (byte* p = span)
            {
                var h = *(OecFrameHeader*)p;

                /* Spec §2.6: check magic and version_major before trusting any
                 * field. A wrong major means the layout may differ, so nothing
                 * below it can be parsed safely. */
                var valid = FrameIntegrity.Validate(span);
                if (valid != OecStatus.Ok)
                {
                    HandleInvalidFrame(valid);
                    Transport.ConsumeData();
                    continue;
                }

                Interlocked.Increment(ref FrameCount);
                int frameLength = sizeof(OecFrameHeader) + (int)h.PayloadLen;

                switch (h.StreamId)
                {
                    case OecStreams.RawBlock:
                    case OecStreams.FilteredBlock:
                        DispatchBlock(h, p, frameLength, h.StreamId == OecStreams.RawBlock);
                        break;
                    case OecStreams.TtlEvent:
                        DispatchTtl(h, p, frameLength);
                        break;
                    case OecStreams.Spike:
                        DispatchSpike(h, p, frameLength);
                        break;
                    case OecStreams.Sync:
                        DispatchSync(h, p, frameLength);
                        break;
                    case OecStreams.ChannelMeta:
                        DispatchMetadata(new ReadOnlySpan<byte>(p + sizeof(OecFrameHeader), (int)h.PayloadLen));
                        break;
                    case OecStreams.StreamClock:
                        DispatchClock(h, new ReadOnlySpan<byte>(p + sizeof(OecFrameHeader), (int)h.PayloadLen));
                        break;
                    case OecStreams.State:
                        DispatchState(new ReadOnlySpan<byte>(p + sizeof(OecFrameHeader), (int)h.PayloadLen));
                        break;
                    case OecStreams.Hello:
                        DispatchHello(p, frameLength);
                        break;
                    case OecStreams.Error:
                        DispatchError(h, p, frameLength);
                        break;
                }
                if ((h.Flags & OecFlags.LostData) != 0) Interlocked.Increment(ref DropCount);
            }
            Transport.ConsumeData();
        }
        } catch (Exception error) {
            Interlocked.Exchange(ref _disposed, 1);
            FailObservers(error);
        } finally {
            if (Volatile.Read(ref _disposed) != 0) CleanupResources();
        }
    }

    /// <summary>Drain any pending ACK frames and complete waiting commands.</summary>
    private unsafe void DrainAcks()
    {
        for (;;)
        {
            var span = Transport.PeekAck();
            if (span.IsEmpty) return;
            if (span.Length >= sizeof(OecFrameHeader) + 6 &&
                FrameIntegrity.Validate(span) == OecStatus.Ok)
            {
                fixed (byte* p = span)
                {
                    var header = *(OecFrameHeader*)p;
                    if (header.StreamId != OecStreams.Ack || header.PayloadLen < 6) {
                        Interlocked.Increment(ref InvalidFrameCount);
                        Transport.ConsumeAck();
                        continue;
                    }
                    byte* body = p + sizeof(OecFrameHeader);
                    uint cookie = *(uint*)(body + 0);
                    ushort status = *(ushort*)(body + 4);
                    if (status != (ushort)OecAckStatus.Pending &&
                        _pendingAcks.TryRemove(cookie, out var tcs))
                        tcs.TrySetResult(status);
                }
            }
            Transport.ConsumeAck();
        }
    }

    /// <summary>Register interest in a command's ACK before posting it.</summary>
    internal Task<ushort> RegisterAck(uint cookie)
    {
        var tcs = new TaskCompletionSource<ushort>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingAcks[cookie] = tcs;
        return tcs.Task;
    }

    private unsafe void DispatchSync(in OecFrameHeader h, byte* p, int len)
    {
        double rate = 30000.0;
        ulong freq = 0;
        StreamMeta[] streams = Array.Empty<StreamMeta>();

        /* SYNC body (spec §3.1): {qpc_freq_hz_u64, fpga_sample_rate_hz_f64} followed
         * by one 11-byte stream_meta per active stream. Count is derived from
         * payload_len, so a producer advertising none stays readable. */
        const int headSize = 16;
        const int metaSize = 11;   // source_id u8 + n_channels u16 + sample_rate f64, packed

        int avail = len - sizeof(OecFrameHeader);
        int payload = h.PayloadLen <= (uint)avail ? (int)h.PayloadLen : avail;

        if (payload >= headSize)
        {
            byte* body = p + sizeof(OecFrameHeader);
            freq = *(ulong*)(body + 0);
            rate = *(double*)(body + 8);

            int nStreams = (payload - headSize) / metaSize;
            if (nStreams > 0)
            {
                streams = new StreamMeta[nStreams];
                byte* meta = body + headSize;
                for (int i = 0; i < nStreams; ++i, meta += metaSize)
                {
                    /* Unaligned reads: the triples are packed, not padded. */
                    streams[i] = new StreamMeta
                    {
                        SourceId     = meta[0],
                        NumChannels  = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(
                                           new ReadOnlySpan<byte>(meta + 1, 2)),
                        SampleRateHz = BitConverter.Int64BitsToDouble(
                                           System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(
                                               new ReadOnlySpan<byte>(meta + 3, 8))),
                    };
                }
                Volatile.Write(ref _streams, streams);
            }
        }

        /* Feed the drift regression from SYNC only (~1 Hz), matching the
         * 60-point / 60-second window; skip zero/degenerate stamps so HELLO or
         * ERROR frames can never poison the fit. */
        lock (_clockLock)
        if (h.HostQpcTicks != 0)
        {
            NativeMethods.DriftAdd(_drift, h.SampleIndex, h.HostQpcTicks);
            if (++_driftPoints >= 2)
            {
                NativeMethods.DriftFit(_drift, out _, out _);
                CheckDriftDivergence(freq);
            }

            lock (_clockLock)
            {
                if (!_haveAnchor && freq != 0)
                {
                    _qpcAnchor = h.HostQpcTicks;
                    _qpcFreq   = freq;
                    _utcAnchor = DateTimeOffset.UtcNow;
                    _haveAnchor = true;
                }
            }
        }

        SyncSubject.OnNext(new SyncPoint {
            SampleIndex = h.SampleIndex,
            HostQpcTicks = h.HostQpcTicks,
            FpgaSampleRateHz = rate,
            Streams = streams
        });
    }

    /// <summary>
    /// A frame that fails magic/version validation (spec §2.6). Bad magic is
    /// garbage — count it and move on. A major-version mismatch is fatal: the
    /// remote speaks a layout we cannot parse, so stop rather than misinterpret it.
    /// </summary>
    private void HandleInvalidFrame(OecStatus status)
    {
        Interlocked.Increment(ref InvalidFrameCount);

        if (status == OecStatus.EVersionMismatch && !_versionMismatchRaised)
        {
            _versionMismatchRaised = true;
            _cts?.Cancel();
            FailObservers(new OpenEphysConnectionException(
                Transport.Name, Endpoint, Interlocked.Read(ref DropCount),
                $"PROTOCOL_VERSION_MISMATCH: the OEconnect plugin emits frame " +
                $"version_major != {OecProtocol.VersionMajor}. Rebuild the plugin " +
                "and the Bonsai package from the same protocol revision."));
        }
        else if (status == OecStatus.EBadMagic && !_badMagicLogged)
        {
            _badMagicLogged = true;
            Trace.WriteLine("[OEconnect] frame failed magic check — ignoring (logged once)");
        }
    }

    /// <summary>ERROR frame (spec §3.1): {code_u16, utf8_len_u16, utf8_msg[]}.</summary>
    private unsafe void DispatchError(in OecFrameHeader h, byte* p, int len)
    {
        const int head = 4;   // code_u16 + utf8_len_u16
        int avail = len - sizeof(OecFrameHeader);
        if (avail < head) return;
        int payload = h.PayloadLen <= (uint)avail ? (int)h.PayloadLen : avail;
        if (payload < head) return;

        byte* body = p + sizeof(OecFrameHeader);
        ushort code = *(ushort*)(body + 0);
        int textLen = *(ushort*)(body + 2);
        if (textLen > payload - head) textLen = payload - head;

        var message = textLen > 0
            ? System.Text.Encoding.UTF8.GetString(body + head, textLen)
            : string.Empty;

        Trace.WriteLine($"[OEconnect] ERROR frame code={code}: {message}");
        StatusSubject.OnNext(new SessionStatus
        {
            IsConnected = Transport.IsConnected && SessionRegistry.IsProducerAlive(Transport),
            Transport = Transport.Name,
            FrameCount = Interlocked.Read(ref FrameCount),
            DropCount = Interlocked.Read(ref DropCount),
            LastErrorCode = code,
            LastErrorMessage = message,
        });
    }

    private unsafe void DispatchHello(byte* p, int len)
    {
        if (len < sizeof(OecFrameHeader) + sizeof(OecHelloBody)) return;
        var body = *(OecHelloBody*)(p + sizeof(OecFrameHeader));
        RemoteMajor     = body.ProtocolMajor;
        RemoteMinor     = body.ProtocolMinor;
        RemotePluginVer = body.PluginVersion;
        RemoteLibVer    = body.LibVersion;
        Negotiated      = true;
        if (RemoteMajor != 1)
        {
            FailObservers(new OpenEphysConnectionException(
                Transport.Name, Endpoint, 0,
                $"OE plugin emits protocol v{RemoteMajor}.{RemoteMinor}; " +
                "this Bonsai package requires v1.x."));
        }
    }

    private void CheckV10Fallback()
    {
        if (Negotiated || _v10FallbackLogged) return;
        if ((DateTime.UtcNow - _startedAt).TotalSeconds <= 2) return;
        /* Producer never sent HELLO; treat as protocol v1.0. */
        RemoteMajor = 1;
        RemoteMinor = 0;
        _v10FallbackLogged = true;
        Trace.WriteLine("[OEconnect] no HELLO within 2s -- assuming protocol v1.0");
    }

    private unsafe void DispatchBlock(in OecFrameHeader h, byte* p, int len, bool raw)
    {
        if (len < sizeof(OecFrameHeader) + sizeof(OecBlockSubheader)) return;
        var sh = *(OecBlockSubheader*)(p + sizeof(OecFrameHeader));

        /* Validate the declared geometry against the bytes we actually have.
         * NumChannels/NumSamples are attacker/garbage-reachable u16s; their
         * product can overflow int and the copy can run past the mapped slot. */
        long elems = (long)sh.NumChannels * sh.NumSamples;
        long needBytes = elems * sizeof(short);
        /* `len` is the ring SLOT size; the frame's real extent is PayloadLen.
         * Bound by both so neither an oversized geometry nor a lying PayloadLen
         * can read past the mapping. */
        long avail = (long)len - sizeof(OecFrameHeader) - sizeof(OecBlockSubheader);
        long declared = (long)h.PayloadLen - sizeof(OecBlockSubheader);
        if (declared >= 0 && declared < avail) avail = declared;
        if (elems < 0 || elems > int.MaxValue || needBytes > avail) return;

        var samples = new short[elems];
        if (elems > 0)
        {
            fixed (short* dst = samples)
            {
                Buffer.MemoryCopy(p + sizeof(OecFrameHeader) + sizeof(OecBlockSubheader),
                                  dst, needBytes, needBytes);
            }
        }
        var descriptors = Volatile.Read(ref _descriptors);
        var channels = Array.Find(descriptors, d => d.SourceId == sh.SourceId)?.Channels;
        var block = new RawBlock(h.SampleIndex, h.HostQpcTicks, h.StreamId,
                                 sh.NumChannels, sh.NumSamples, samples, sh.SourceId,
                                 channels ?? Array.Empty<ChannelInfo>(), sh.Reserved);
        if (TrySampleToHostTime(sh.SourceId, sh.Reserved, h.SampleIndex, out var sampleTime))
            Volatile.Write(ref _estimatedLagMs, (DateTimeOffset.UtcNow - sampleTime).TotalMilliseconds);
        Volatile.Write(ref _nextSample[sh.SourceId], (long)(h.SampleIndex + sh.NumSamples));
        (raw ? RawSubject : FilteredSubject).OnNext(block);
    }

    private unsafe void DispatchTtl(in OecFrameHeader h, byte* p, int len)
    {
        if (len < sizeof(OecFrameHeader) + 4) return;
        byte* body = p + sizeof(OecFrameHeader);
        TtlSubject.OnNext(new TtlEvent {
            SampleIndex = h.SampleIndex,
            HostQpcTicks = h.HostQpcTicks,
            Line = body[0], Edge = body[1], BoardId = body[2]
        });
    }

    private unsafe void DispatchSpike(in OecFrameHeader h, byte* p, int len)
    {
        /* Body: electrode_u16 + unit_u16 + threshold_f32 + int16 waveform[n]. */
        const int HEAD = 8;

        /* `len` is the ring SLOT size, not the frame size, so the waveform length
         * must come from the header's PayloadLen -- clamped to what we actually
         * mapped, since PayloadLen arrives from an untrusted producer. */
        int avail = len - sizeof(OecFrameHeader);
        if (avail < HEAD) return;
        int payload = h.PayloadLen <= (uint)avail ? (int)h.PayloadLen : avail;
        if (payload < HEAD) return;

        byte* body = p + sizeof(OecFrameHeader);
        ushort electrode = *(ushort*)(body + 0);
        ushort unit = *(ushort*)(body + 2);
        float thr = *(float*)(body + 4);

        int wfBytes = (payload - HEAD) & ~1;          /* whole int16 samples only */
        var wf = new short[wfBytes / sizeof(short)];
        if (wfBytes > 0)
        {
            fixed (short* dst = wf)
            {
                Buffer.MemoryCopy(body + HEAD, dst, wfBytes, wfBytes);
            }
        }
        SpikeSubject.OnNext(new SpikeEvent {
            SampleIndex = h.SampleIndex,
            HostQpcTicks = h.HostQpcTicks,
            ElectrodeId = electrode,
            UnitId = unit,
            Threshold = thr,
            Waveform = wf
        });
    }

    /// <summary>Residual RMS above which the clock fit is considered diverged (spec §2.5).</summary>
    private const double DriftDivergenceThresholdMicros = 5.0;

    /// <summary>
    /// Spec §2.5: a residual RMS over 5 µs means the fit no longer describes the
    /// data — typically a USB hiccup shifted the sample/clock relationship. Reset
    /// the window so the next points build a fresh fit, and count it. Deliberately
    /// NOT an OnError: drift glitches are expected during normal operation.
    /// </summary>
    private void CheckDriftDivergence(ulong qpcFreq)
    {
        if (qpcFreq == 0) return;   // cannot convert ticks to microseconds yet

        double residualTicks = NativeMethods.DriftResidualRms(_drift);
        if (residualTicks < 0) return;   // no fit yet

        double residualMicros = residualTicks * 1_000_000.0 / qpcFreq;
        if (residualMicros <= DriftDivergenceThresholdMicros) return;

        NativeMethods.DriftReset(_drift);
        _driftPoints = 0;
        Interlocked.Increment(ref DriftResetCount);
        Trace.WriteLine(
            $"[OEconnect] drift fit diverged (residual {residualMicros:F1} us > " +
            $"{DriftDivergenceThresholdMicros} us); window reset");
    }

    public ulong PredictQpc(ulong sampleIndex) {
        lock (_clockLock) return Volatile.Read(ref _resourcesDisposed) != 0
            ? 0 : NativeMethods.DriftPredictQpc(_drift, sampleIndex);
    }

    /// <summary>
    /// Map an FPGA sample index to host wall-clock time using the drift fit
    /// (sample -> producer QPC) plus the SYNC clock anchor (QPC -> UTC).
    /// Returns false until both a fit and an anchor are available.
    /// </summary>
    internal bool TrySampleToHostTime(ulong sampleIndex, out DateTimeOffset time)
    {
        time = default;
        lock (_clockLock)
        {
            if (Volatile.Read(ref _resourcesDisposed) != 0) return false;
            ulong qpc = NativeMethods.DriftPredictQpc(_drift, sampleIndex);
            if (qpc == 0) return false;
            if (!_haveAnchor || _qpcFreq == 0) return false;
            /* Signed delta: samples may predict before or after the anchor. */
            double deltaSec = ((double)qpc - _qpcAnchor) / _qpcFreq;
            time = _utcAnchor.AddSeconds(deltaSec);
            return true;
        }
    }

    private void FailObservers(Exception error)
    {
        RawSubject.OnError(error);
        FilteredSubject.OnError(error);
        SpikeSubject.OnError(error);
        TtlSubject.OnError(error);
        SyncSubject.OnError(error);
        StatusSubject.OnError(error);
        MetadataSubject.OnError(error);
        RecordingSubject.OnError(error);
        ClockSubject.OnError(error);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _cts?.Cancel();
        if (_reader == Thread.CurrentThread) return;
        // A blocked user observer must not cause the transport to be freed while
        // its callback still owns a frame. The reader will release it in finally.
        if (_reader != null && !_reader.Join(1000)) return;
        CleanupResources();
    }

    private void CleanupResources()
    {
        if (Interlocked.Exchange(ref _resourcesDisposed, 1) != 0) return;
        Transport.ConnectionLost -= OnTransportConnectionLost;
        foreach (var pending in _pendingAcks.Values) pending.TrySetCanceled();
        _pendingAcks.Clear();
        Transport.Dispose();
        lock (_clockLock) {
            NativeMethods.DriftDestroy(_drift);
            foreach (var fit in _clockFits.Values) NativeMethods.DriftDestroy(fit.Native);
            _clockFits.Clear();
        }
        RawSubject.OnCompleted();
        FilteredSubject.OnCompleted();
        SpikeSubject.OnCompleted();
        TtlSubject.OnCompleted();
        SyncSubject.OnCompleted();
        StatusSubject.OnCompleted();
        MetadataSubject.OnCompleted();
        RecordingSubject.OnCompleted();
        ClockSubject.OnCompleted();
        _cts?.Dispose();
    }
}
