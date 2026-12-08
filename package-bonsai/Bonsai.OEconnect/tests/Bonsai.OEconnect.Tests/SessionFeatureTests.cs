using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using Bonsai.OEconnect.Data;
using Bonsai.OEconnect.Interop;
using Bonsai.OEconnect.Operators;
using Bonsai.OEconnect.Sessions;
using Bonsai.OEconnect.Transport;
using Xunit;

namespace Bonsai.OEconnect.Tests;

public class SessionFeatureTests
{
    private sealed class Transport : ITransportClient
    {
        internal readonly ConcurrentQueue<byte[]> Data = new(), Acks = new();
        internal Action<byte[]>? OnCommand;
        internal int ConsumedAcks;
        internal bool Disposed;
        public event EventHandler<string>? ConnectionLost;
        public string Name => "fixture";
        public bool IsConnected => !Disposed;
        internal long Heartbeat;
        public ulong ProducerHeartbeatNs => (ulong)Interlocked.Read(ref Heartbeat);
        public bool Start(string endpoint) => true;
        public void Stop() => Disposed = true;
        public void Dispose() => Stop();
        public ReadOnlySpan<byte> PeekData() => Data.TryPeek(out var frame) ? frame : default;
        public ReadOnlySpan<byte> PeekAck() => Acks.TryPeek(out var frame) ? frame : default;
        public void ConsumeData() => Data.TryDequeue(out _);
        public void ConsumeAck() { Acks.TryDequeue(out _); Interlocked.Increment(ref ConsumedAcks); }
        public bool PostCmd(ReadOnlySpan<byte> frame) { OnCommand?.Invoke(frame.ToArray()); return true; }
        internal void Disconnect() => ConnectionLost?.Invoke(this, "fixture disconnect");
    }
    private static byte[] Frame(ushort stream, byte[] body, ulong sample = 0, ulong qpc = 0)
    {
        var frame = new byte[32 + body.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(frame, 0x3143454F);
        frame[4] = 1; frame[5] = 2;
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(6), stream);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(8), (uint)body.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(frame.AsSpan(12), sample);
        BinaryPrimitives.WriteUInt64LittleEndian(frame.AsSpan(20), qpc);
        body.CopyTo(frame, 32);
        return frame;
    }
    private static byte[] Ack(uint cookie, ushort status)
    {
        var body = new byte[6];
        BinaryPrimitives.WriteUInt32LittleEndian(body, cookie);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), status);
        return Frame(OecStreams.Ack, body);
    }
    private static void Double(Span<byte> bytes, double value) =>
        BinaryPrimitives.WriteInt64LittleEndian(bytes, BitConverter.DoubleToInt64Bits(value));

    [Fact]
    public async Task PendingAckWaitsForCompletionAndRefusalReachesCaller()
    {
        var transport = new Transport();
        using var session = new Session(transport, "fixture");
        uint cookie = 0;
        transport.OnCommand = bytes => {
            cookie = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(34));
            transport.Acks.Enqueue(Ack(cookie, (ushort)OecAckStatus.Pending));
        };
        session.StartReader();
        var command = session.SendCommandAsync(OecCmds.StartAcq, ReadOnlyMemory<byte>.Empty, TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref transport.ConsumedAcks) > 0, 2000));
        Assert.False(command.IsCompleted);
        transport.Acks.Enqueue(Ack(cookie, (ushort)OecAckStatus.Completed));
        Assert.Equal((ushort)OecAckStatus.Completed, await command);

        transport.OnCommand = bytes => transport.Acks.Enqueue(
            Ack(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(34)), (ushort)OecAckStatus.Busy));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            session.SendCommandAsync(OecCmds.StopAcq, ReadOnlyMemory<byte>.Empty, TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
        transport.OnCommand = null;
        await Assert.ThrowsAsync<TimeoutException>(() =>
            session.SendCommandAsync(OecCmds.GetState, ReadOnlyMemory<byte>.Empty, TimeSpan.FromMilliseconds(20), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CommandDeadlineIncludesPostingAndCancellation()
    {
        var transport = new Transport();
        using var session = new Session(transport, "fixture");
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var exited = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var testCancellation = TestContext.Current.CancellationToken;
        transport.OnCommand = _ => {
            entered.TrySetResult(true);
            try { release.Wait(testCancellation); }
            finally { exited.TrySetResult(true); }
        };
        try
        {
            var pending = session.SendCommandAsync(OecCmds.GetState, ReadOnlyMemory<byte>.Empty, TimeSpan.FromSeconds(2), testCancellation);
            Assert.Same(entered.Task, await Task.WhenAny(entered.Task, pending));
            await Assert.ThrowsAsync<TimeoutException>(() => pending);
        }
        finally {
            release.Set();
            if (entered.Task.IsCompleted)
                Assert.Same(exited.Task, await Task.WhenAny(exited.Task, Task.Delay(TimeSpan.FromSeconds(10), testCancellation)));
        }
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.SendCommandAsync(
            OecCmds.GetState, ReadOnlyMemory<byte>.Empty, TimeSpan.FromSeconds(5), cancellation.Token));
    }

    [Fact]
    public void MetadataPagesAreCommittedTogetherAndScaleChannelMajorData()
    {
        var transport = new Transport();
        using var session = new Session(transport, "fixture");
        using var received = new ManualResetEventSlim();
        RawBlock block = default;
        using var subscription = session.RawSubject.Subscribe(value => { block = value; received.Set(); });
        byte[] page = new byte[22 + 184];
        BinaryPrimitives.WriteUInt32LittleEndian(page, 7);
        page[4] = 0; page[5] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(page.AsSpan(8), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(page.AsSpan(10), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(page.AsSpan(12), 101);
        Double(page.AsSpan(14), 30000);
        for (int i = 0; i < 2; i++) {
            int offset = 22 + i * 92;
            BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(offset), (uint)(10 + i));
            Double(page.AsSpan(offset + 4), i == 0 ? 0.195 : 0.2);
            System.Text.Encoding.UTF8.GetBytes(i == 0 ? "CH10" : "CH11").CopyTo(page, offset + 12);
            System.Text.Encoding.UTF8.GetBytes("uV").CopyTo(page, offset + 76);
        }
        transport.Data.Enqueue(Frame(OecStreams.ChannelMeta, page));
        byte[] body = new byte[16];
        BinaryPrimitives.WriteUInt16LittleEndian(body, 2);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2), 2);
        for (int i = 0; i < 4; i++) BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(8 + i * 2), (short)((i + 1) * 100));
        transport.Data.Enqueue(Frame(OecStreams.RawBlock, body));
        session.StartReader();
        Assert.True(received.Wait(2000, TestContext.Current.CancellationToken));
        Assert.Equal(2, block.Channels.Count);
        Assert.Equal(10u, block.Channels[0].OriginalIndex);
        var scaled = SampleScaling.Convert(block, true);
        Assert.Equal(19.5, scaled.Samples.Span[0], 8);
        Assert.Equal(39, scaled.Samples.Span[1], 8);
        Assert.Equal(60, scaled.Samples.Span[2], 8);
        Assert.Equal(80, scaled.Samples.Span[3], 8);
    }

    [Fact]
    public void SecondaryClockHasIndependentOriginRateAndAcquisitionEpoch()
    {
        var transport = new Transport();
        using var session = new Session(transport, "fixture");
        using var observed = new CountdownEvent(4);
        using var subscription = session.ClockSubject.Subscribe(_ => observed.Signal());
        var utc = new DateTimeOffset(2026, 12, 6, 0, 0, 0, TimeSpan.Zero);
        for (int point = 0; point < 2; point++) for (byte source = 0; source < 2; source++) {
            var body = new byte[32]; body[0] = source;
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), 9);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4), 32);
            BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(8), 10000);
            Double(body.AsSpan(16), source == 0 ? 30000 : 2500);
            BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(24), (ulong)utc.AddSeconds(point).ToUnixTimeMilliseconds() * 1000000);
            ulong sample = (ulong)(source == 0 ? 5000 + point * 30000 : 400 + point * 2500);
            transport.Data.Enqueue(Frame(OecStreams.StreamClock, body, sample, (ulong)(1000000 + point * 10000)));
        }
        session.StartReader();
        Assert.True(observed.Wait(2000, TestContext.Current.CancellationToken));
        Assert.True(session.TrySampleToHostTime(0, 9, 20000, out var first));
        Assert.True(session.TrySampleToHostTime(1, 9, 1650, out var second));
        Assert.Equal(utc.AddMilliseconds(500), first);
        Assert.Equal(first, second);
        Assert.False(session.TrySampleToHostTime(1, 8, 1650, out _));
    }

    [Fact]
    public void DisposeInsideOnNextDefersNativeCleanupUntilCallbackReturns()
    {
        var transport = new Transport();
        var session = new Session(transport, "fixture");
        using var completed = new ManualResetEventSlim();
        using var sub = session.RawSubject.Subscribe(_ => session.Dispose(), () => completed.Set());
        var body = new byte[10];
        BinaryPrimitives.WriteUInt16LittleEndian(body, 1);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2), 1);
        transport.Data.Enqueue(Frame(OecStreams.RawBlock, body));
        session.StartReader();
        Assert.True(completed.Wait(2000, TestContext.Current.CancellationToken));
        Assert.True(transport.Disposed);
    }

    [Fact]
    public void StatePagesCommitOnlyAfterAllNodesArrive()
    {
        var transport = new Transport();
        using var session = new Session(transport, "fixture");
        using var received = new ManualResetEventSlim();
        using var subscription = session.RecordingSubject.Subscribe(_ => received.Set());
        byte[] Page(int first, int count)
        {
            var body = new byte[720 + count * 520];
            BinaryPrimitives.WriteUInt32LittleEndian(body, 17);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4), 8);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(8), 5);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(10), (ushort)first);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(12), (ushort)count);
            body[14] = body[15] = 1;
            System.Text.Encoding.UTF8.GetBytes("prefix_").CopyTo(body, 80);
            for (int i = 0; i < count; ++i)
            {
                int offset = 720 + i * 520;
                BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(offset), 100 + first + i);
                BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(offset + 4), 3);
                System.Text.Encoding.UTF8.GetBytes("C:/recordings/" + (first + i)).CopyTo(body, offset + 8);
            }
            return Frame(OecStreams.State, body);
        }
        transport.Data.Enqueue(Page(4, 1));
        session.StartReader();
        Assert.False(received.Wait(100, TestContext.Current.CancellationToken));
        Assert.Null(session.Recording);
        transport.Data.Enqueue(Page(0, 4));
        Assert.True(received.Wait(2000, TestContext.Current.CancellationToken));
        Assert.Equal(5, session.Recording!.RecordNodes.Count);
        Assert.Equal(104, session.Recording.RecordNodes[4].NodeId);
        Assert.Equal("C:/recordings/4", session.Recording.RecordNodes[4].Directory);
        Assert.Equal("prefix_", session.Recording.Prefix);
        Assert.Equal(17u, session.Recording.RequestCookie);
        Assert.True(session.Recording.IsAcquiring && session.Recording.IsRecording);
    }

    [Fact]
    public void ARunningSessionFailsWhenItsKnownProducerHeartbeatStops()
    {
        var transport = new Transport {
            Heartbeat = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000000
        };
        using var session = new Session(transport, "fixture");
        using var received = new ManualResetEventSlim();
        Exception? failure = null;
        using var subscription = session.RawSubject.Subscribe(_ => { }, error => {
            failure = error; received.Set();
        });
        session.StartReader();
        Interlocked.Exchange(ref transport.Heartbeat,
            (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 10000) * 1000000);
        Assert.True(received.Wait(2000, TestContext.Current.CancellationToken));
        Assert.IsType<OpenEphysConnectionException>(failure);
        Assert.Contains("heartbeat", failure!.Message);
    }

    [Fact]
    public void TransportFailureReachesEverySource()
    {
        var transport = new Transport();
        using var session = new Session(transport, "fixture");
        using var observed = new CountdownEvent(3);
        using var a = session.FilteredSubject.Subscribe(_ => { }, _ => observed.Signal());
        using var b = session.TtlSubject.Subscribe(_ => { }, _ => observed.Signal());
        using var c = session.RecordingSubject.Subscribe(_ => { }, _ => observed.Signal());
        session.StartReader();
        transport.Disconnect();
        Assert.True(observed.Wait(2000, TestContext.Current.CancellationToken));
    }
}
