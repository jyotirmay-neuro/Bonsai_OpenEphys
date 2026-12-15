using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Subjects;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Bonsai.OEconnect.Data;
using Bonsai.OEconnect.Interop;

namespace Bonsai.OEconnect.Sessions;

public sealed partial class Session
{
    public readonly ReplaySubject<StreamDescriptor> MetadataSubject = new(16);
    public readonly ReplaySubject<RecordingState> RecordingSubject = new(1);
    public readonly Subject<StreamClockPoint> ClockSubject = new();
    private StreamDescriptor[] _descriptors = Array.Empty<StreamDescriptor>();
    private RecordingState? _recordingState;
    public IReadOnlyList<StreamDescriptor> Descriptors => Array.AsReadOnly(Volatile.Read(ref _descriptors));
    public RecordingState? Recording => Volatile.Read(ref _recordingState);
    private double _estimatedLagMs = double.NaN;
    public double EstimatedLagMs => Volatile.Read(ref _estimatedLagMs);
    private readonly long[] _nextSample = NewSampleTable();
    private static long[] NewSampleTable() { var table = new long[256]; for (int i = 0; i < table.Length; ++i) table[i] = -1; return table; }
    /// <summary>Sample number that follows the newest continuous block received
    /// for this stream, or -1 before any block arrived.</summary>
    internal long NextSampleIndex(byte sourceId) => Volatile.Read(ref _nextSample[sourceId]);
    internal double SampleRate(byte sourceId) =>
        Array.Find(Volatile.Read(ref _descriptors), d => d.SourceId == sourceId)?.SampleRateHz ?? double.NaN;
    private uint _metadataGeneration;
    private readonly Dictionary<byte, ChannelPage> _channelPages = new();
    private readonly Dictionary<byte, ClockFit> _clockFits = new();
    private uint _stateGeneration;
    private RecordNodeState?[] _recordNodes = Array.Empty<RecordNodeState?>();
    private int _receivedNodes;
    private int _resourcesDisposed;
    private int _disposed;
    private string? _transportFailure;

    private sealed class ChannelPage
    {
        internal readonly ChannelInfo?[] Channels;
        internal int Received;
        internal readonly ushort StreamId;
        internal readonly double Rate;
        internal ChannelPage(int count, ushort id, double rate) { Channels = new ChannelInfo?[count]; StreamId = id; Rate = rate; }
    }
    private sealed class ClockFit
    {
        internal IntPtr Native = NativeMethods.DriftCreate();
        internal ulong LastSample, Frequency, Anchor;
        internal int Points;
        internal ushort Epoch;
        internal DateTimeOffset Utc;
    }
    private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    private static string Text(ReadOnlySpan<byte> value)
    {
        int nul = value.IndexOf((byte)0);
        if (nul >= 0) value = value.Slice(0, nul);
        return Encoding.UTF8.GetString(value.ToArray());
    }
    private static double Double(ReadOnlySpan<byte> value) =>
        BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(value));

    private void DispatchMetadata(ReadOnlySpan<byte> body)
    {
        if (body.Length < 22) { Interlocked.Increment(ref InvalidFrameCount); return; }
        uint generation = BinaryPrimitives.ReadUInt32LittleEndian(body);
        byte source = body[4], streams = body[5];
        int first = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(6));
        int count = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(8));
        int total = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(10));
        ushort streamId = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(12));
        double rate = Double(body.Slice(14));
        if (streams > 16 || (streams > 0 && source >= streams) ||
            first + count > total || body.Length != 22 + count * 92 ||
            (streams > 0 && (!Finite(rate) || rate <= 0)))
        { Interlocked.Increment(ref InvalidFrameCount); return; }
        if (generation != _metadataGeneration)
        {
            _metadataGeneration = generation;
            _channelPages.Clear();
        }
        if (streams == 0) {
            Volatile.Write(ref _descriptors, Array.Empty<StreamDescriptor>());
            lock (_clockLock) {
                foreach (var fit in _clockFits.Values) NativeMethods.DriftDestroy(fit.Native);
                _clockFits.Clear();
            }
            return;
        }
        if (!_channelPages.TryGetValue(source, out var page))
            _channelPages[source] = page = new ChannelPage(total, streamId, rate);
        if (page.Channels.Length != total || page.StreamId != streamId || page.Rate != rate)
        { Interlocked.Increment(ref InvalidFrameCount); return; }
        for (int i = 0; i < count; ++i)
        {
            var entry = body.Slice(22 + i * 92, 92);
            double scale = Double(entry.Slice(4));
            if (!Finite(scale) || scale <= 0 || scale > double.MaxValue / 32768)
            { Interlocked.Increment(ref InvalidFrameCount); return; }
            var channel = new ChannelInfo {
                OriginalIndex = BinaryPrimitives.ReadUInt32LittleEndian(entry), BitVolts = scale,
                Name = Text(entry.Slice(12, 64)), Units = Text(entry.Slice(76, 16))
            };
            if (page.Channels[first + i] == null) ++page.Received;
            page.Channels[first + i] = channel;
        }
        if (_channelPages.Count != streams || _channelPages.Values.Any(p => p.Received != p.Channels.Length)) return;
        var descriptors = _channelPages.OrderBy(p => p.Key).Select(p => new StreamDescriptor {
            Generation = generation, SourceId = p.Key, OpenEphysStreamId = p.Value.StreamId,
            SampleRateHz = p.Value.Rate, Channels = Array.AsReadOnly(p.Value.Channels.Select(c => c!).ToArray())
        }).ToArray();
        var previous = Volatile.Read(ref _descriptors);
        Volatile.Write(ref _descriptors, descriptors);
        if (previous.Length == 0 || previous[0].Generation != generation)
        {
            lock (_clockLock)
            {
                foreach (var fit in _clockFits.Values) NativeMethods.DriftDestroy(fit.Native);
                _clockFits.Clear();
            }
            foreach (var descriptor in descriptors) MetadataSubject.OnNext(descriptor);
        }
    }

    private void DispatchState(ReadOnlySpan<byte> body)
    {
        if (body.Length < 720) { Interlocked.Increment(ref InvalidFrameCount); return; }
        uint generation = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4));
        int total = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(8));
        int first = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(10));
        int count = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(12));
        if (total > 1024 || first + count > total || body.Length != 720 + count * 520 ||
            body[14] > 1 || body[15] > 1)
        { Interlocked.Increment(ref InvalidFrameCount); return; }
        if (_stateGeneration != generation)
        {
            _stateGeneration = generation;
            _recordNodes = new RecordNodeState?[total];
            _receivedNodes = 0;
        }
        if (_recordNodes.Length != total) { Interlocked.Increment(ref InvalidFrameCount); return; }
        for (int i = 0; i < count; ++i)
        {
            var entry = body.Slice(720 + i * 520, 520);
            if (_recordNodes[first + i] == null) ++_receivedNodes;
            _recordNodes[first + i] = new RecordNodeState {
                NodeId = BinaryPrimitives.ReadInt32LittleEndian(entry),
                RecordingNumber = BinaryPrimitives.ReadInt32LittleEndian(entry.Slice(4)),
                Directory = Text(entry.Slice(8, 512))
            };
        }
        if (_receivedNodes != total) return;
        var state = new RecordingState {
            RequestCookie = BinaryPrimitives.ReadUInt32LittleEndian(body), Generation = generation,
            IsAcquiring = body[14] != 0, IsRecording = body[15] != 0,
            BoardName = Text(body.Slice(16, 64)), Prefix = Text(body.Slice(80, 128)),
            ParentDirectory = Text(body.Slice(208, 512)),
            RecordNodes = Array.AsReadOnly(_recordNodes.Select(n => n!).ToArray())
        };
        Volatile.Write(ref _recordingState, state);
        RecordingSubject.OnNext(state);
    }

    private void DispatchClock(in OecFrameHeader header, ReadOnlySpan<byte> body)
    {
        if (body.Length != 32) { Interlocked.Increment(ref InvalidFrameCount); return; }
        byte source = body[0];
        ushort epoch = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(1));
        uint block = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4));
        ulong frequency = BinaryPrimitives.ReadUInt64LittleEndian(body.Slice(8));
        double rate = Double(body.Slice(16));
        ulong unixNs = BinaryPrimitives.ReadUInt64LittleEndian(body.Slice(24));
        if (source >= 16 || frequency == 0 || !Finite(rate) || rate <= 0 || header.HostQpcTicks == 0)
        { Interlocked.Increment(ref InvalidFrameCount); return; }
        double residual;
        DateTimeOffset utc = DateTimeOffset.FromUnixTimeMilliseconds((long)(unixNs / 1_000_000))
            .AddTicks((long)(unixNs % 1_000_000 / 100));
        lock (_clockLock)
        {
            if (!_clockFits.TryGetValue(source, out var fit)) _clockFits[source] = fit = new ClockFit();
            if (fit.Epoch != epoch || (fit.Points != 0 && header.SampleIndex < fit.LastSample) ||
                (fit.Frequency != 0 && fit.Frequency != frequency))
            { NativeMethods.DriftReset(fit.Native); fit.Points = 0; }
            if (fit.Points != 0 && header.SampleIndex == fit.LastSample) return;
            NativeMethods.DriftAdd(fit.Native, header.SampleIndex, header.HostQpcTicks);
            ++fit.Points;
            fit.Epoch = epoch;
            fit.LastSample = header.SampleIndex;
            fit.Frequency = frequency;
            fit.Anchor = header.HostQpcTicks;
            fit.Utc = utc;
            if (fit.Points >= 2) NativeMethods.DriftFit(fit.Native, out _, out _);
            residual = Math.Max(0, NativeMethods.DriftResidualRms(fit.Native)) * 1e6 / frequency;
            double tolerance = Math.Max(100, 2.0 * block / rate * 1e6);
            if (residual > tolerance)
            { NativeMethods.DriftReset(fit.Native); fit.Points = 0; Interlocked.Increment(ref DriftResetCount); }
        }
        ClockSubject.OnNext(new StreamClockPoint {
            SourceId = source, SampleIndex = header.SampleIndex, HostQpcTicks = header.HostQpcTicks,
            SampleRateHz = rate, ResidualMicroseconds = residual, ProducerTime = utc
        });
    }

    internal bool TrySampleToHostTime(byte source, ulong sampleIndex, out DateTimeOffset time) =>
        TrySampleToHostTime(source, 0, sampleIndex, out time);

    internal bool TrySampleToHostTime(byte source, ushort epoch, ulong sampleIndex, out DateTimeOffset time)
    {
        lock (_clockLock)
        {
            time = default;
            if (_clockFits.TryGetValue(source, out var fit))
            {
                if (fit.Points < 2 || fit.Epoch != epoch) return false;
                ulong predicted = NativeMethods.DriftPredictQpc(fit.Native, sampleIndex);
                double seconds = ((double)predicted - fit.Anchor) / fit.Frequency;
                if (!Finite(seconds) || seconds < -1e9 || seconds > 1e9) return false;
                try { time = fit.Utc.AddSeconds(seconds); return true; }
                catch (ArgumentOutOfRangeException) { return false; }
            }
            return source == 0 && TrySampleToHostTime(sampleIndex, out time);
        }
    }

    public async Task<ushort> SendCommandAsync(ushort commandId, ReadOnlyMemory<byte> arguments,
                                               TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(nameof(Session));
        if (timeout <= TimeSpan.Zero || timeout.TotalMilliseconds > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(timeout));
        uint cookie = CmdSender.NextCookie();
        var completion = RegisterAck(cookie);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var deadline = Task.Delay(timeout, stop.Token);
        try
        {
            var frame = CmdSender.BuildCmd(commandId, cookie, arguments.Span);
            var posting = Task.Run(() => Transport.PostCmd(frame), stop.Token);
            if (await Task.WhenAny(posting, deadline).ConfigureAwait(false) != posting)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new TimeoutException("Open Ephys command could not be posted before its deadline");
            }
            bool posted = await posting.ConfigureAwait(false);
            if (!posted) throw new OpenEphysConnectionException(Transport.Name, Endpoint, DropCount, "Command could not be posted");
            if (await Task.WhenAny(completion, deadline).ConfigureAwait(false) != completion)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new TimeoutException("Open Ephys command did not complete before its deadline");
            }
            stop.Cancel();
            ushort status = await completion.ConfigureAwait(false);
            if (status != (ushort)OecAckStatus.Ok && status != (ushort)OecAckStatus.Completed)
                throw new InvalidOperationException($"Open Ephys command {commandId} was refused with ACK status {(OecAckStatus)status}");
            return status;
        }
        finally { stop.Cancel(); _pendingAcks.TryRemove(cookie, out _); }
    }
}
