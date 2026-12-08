using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Threading;
using NetMQ;
using NetMQ.Monitoring;
using NetMQ.Sockets;

namespace Bonsai.OEconnect.Transport;

internal sealed class ZmqClient : ITransportClient, IWaitableTransportClient
{
    /* Spec §5.4 / §5.6. */
    private const int RcvHwm = 4096;
    private const int HeartbeatIntervalMs = 500;
    private const int HeartbeatTimeoutMs = 2000;

    private SubscriberSocket? _sub;
    private RequestSocket?    _req;
    private NetMQMonitor?     _monitor;
    private Thread?           _drainer;
    private CancellationTokenSource? _cts;

    private readonly ConcurrentQueue<byte[]> _dataQ = new();
    private readonly ConcurrentQueue<byte[]> _ackQ  = new();
    private byte[]? _lastData;
    private byte[]? _lastAck;
    private int _queuedData;
    private bool _lostDataPending;
    private readonly AutoResetEvent _ready = new(false);
    private int _queuedAck;
    private int _stopping = 1;

    /* NetMQ sockets are not thread-safe, and several operators post commands from
     * different Rx threads. Spec §5.5: one command in flight at a time. */
    private readonly object _cmdLock = new();
    private int _connectionLostRaised;

    public event EventHandler<string>? ConnectionLost;

    private void RaiseConnectionLost(string reason)
    {
        /* Report once: a flapping peer must not spam OnError. */
        if (Interlocked.Exchange(ref _connectionLostRaised, 1) != 0) return;
        ConnectionLost?.Invoke(this, reason);
    }

    public string Name => "Zmq";
    public bool IsConnected => _sub != null && Volatile.Read(ref _connectionLostRaised) == 0;
    public ulong ProducerHeartbeatNs => 0;

    public bool Start(string endpointPair)
    {
        Stop();
        var sep = endpointPair.IndexOf('|');
        if (sep < 0) return false;
        var pubEp = endpointPair.Substring(0, sep);
        var repEp = endpointPair.Substring(sep + 1);

        /* Throws for a non-loopback endpoint with no server key configured — the
         * plugin would refuse such a connection anyway, so fail loudly here rather
         * than hang on a handshake that can never complete. */
        var curve = ZmqSecurity.Resolve(pubEp, repEp);

        Interlocked.Exchange(ref _connectionLostRaised, 0);
        Volatile.Write(ref _stopping, 0);
        try
        {
        _sub = new SubscriberSocket();
        ZmqSecurity.Apply(_sub, curve);          // must precede Connect
        /* Spec §5.4: generous receive HWM so a briefly-stalled Bonsai workflow
         * doesn't make the broker drop frames on our behalf. */
        _sub.Options.Linger = TimeSpan.Zero;
        _sub.Options.ReceiveHighWatermark = RcvHwm;
        _sub.SubscribeToAnyTopic();
        _sub.Connect(pubEp);

        _req = new RequestSocket();
        _req.Options.Linger = TimeSpan.Zero;
        ZmqSecurity.Apply(_req, curve);          // must precede Connect
        /* Spec §5.6: heartbeat the control socket so a dead peer is detected
         * rather than leaving a REQ blocked until its receive timeout. */
        _req.Options.HeartbeatInterval = TimeSpan.FromMilliseconds(HeartbeatIntervalMs);
        _req.Options.HeartbeatTimeout = TimeSpan.FromMilliseconds(HeartbeatTimeoutMs);
        _req.Connect(repEp);

        /* Spec §5.6: a control-channel disconnect surfaces as OnError upstream. */
        _monitor = new NetMQMonitor(_req, $"inproc://oec.mon.{Guid.NewGuid():N}",
                                    SocketEvents.Disconnected | SocketEvents.Closed);
        _monitor.Disconnected += (_, e) => RaiseConnectionLost($"control channel disconnected from {repEp}");
        _monitor.StartAsync();

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _drainer = new Thread(() => DrainLoop(token)) { IsBackground = true, Name = "OEconnect-ZMQ-drain" };
        _drainer.Start();
        return true;
        }
        catch
        {
            Stop();
            throw;
        }
    }

    public void Stop()
    {
        Volatile.Write(ref _stopping, 1);
        _cts?.Cancel();
        _ready.Set();
        // Do not dispose the socket while its bounded receive is still executing.
        if (_drainer != Thread.CurrentThread) _drainer?.Join();
        _drainer = null;
        /* Stop the monitor before its socket, or it observes the close and fires. */
        if (_monitor != null) { _monitor.Stop(); _monitor.Dispose(); _monitor = null; }
        lock (_cmdLock) { _req?.Dispose(); _req = null; }
        _sub?.Dispose(); _sub = null;
        _cts?.Dispose(); _cts = null;
        while (_dataQ.TryDequeue(out _)) { }
        while (_ackQ.TryDequeue(out _)) { }
        _lastData = _lastAck = null;
        _queuedData = _queuedAck = 0;
        _lostDataPending = false;
    }

    private void DrainLoop(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && _sub != null)
            {
                var parts = new System.Collections.Generic.List<byte[]>();
                if (!_sub.TryReceiveMultipartBytes(TimeSpan.FromMilliseconds(50), ref parts)) continue;
                if (parts.Count != 2 || parts[0].Length != 2) continue;
                var body = parts[1];
                if (FrameIntegrity.Validate(body) != Interop.OecStatus.Ok ||
                    body.Length != 32L + BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(8))) continue;
                var stream = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(6));
                if (BinaryPrimitives.ReadUInt16LittleEndian(parts[0]) != stream) continue;
                if (stream == Interop.OecStreams.Ack) EnqueueAck(body);
                else EnqueueData(body);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            RaiseConnectionLost($"data receive failed: {ex.Message}");
        }
    }

    private bool EnqueueAck(byte[] body)
    {
        if (Interlocked.Increment(ref _queuedAck) > RcvHwm)
        {
            Interlocked.Decrement(ref _queuedAck);
            return false;
        }
        _ackQ.Enqueue(body);
        _ready.Set();
        return true;
    }

    public bool WaitForData(int timeoutMilliseconds)
    {
        if (timeoutMilliseconds < 0) throw new ArgumentOutOfRangeException(nameof(timeoutMilliseconds));
        if (_lastData != null || _lastAck != null || !_dataQ.IsEmpty || !_ackQ.IsEmpty) return true;
        return Volatile.Read(ref _stopping) == 0 && _ready.WaitOne(timeoutMilliseconds);
    }

    internal void EnqueueData(byte[] body)
    {
        if (Interlocked.Increment(ref _queuedData) > RcvHwm)
        {
            Interlocked.Decrement(ref _queuedData);
            _lostDataPending = true;
            return;
        }
        if (_lostDataPending && body.Length >= 32)
        {
            var flags = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(28));
            BinaryPrimitives.WriteUInt16LittleEndian(
                body.AsSpan(28), (ushort)(flags | Interop.OecFlags.LostData));
            _lostDataPending = false;
        }
        _dataQ.Enqueue(body);
        _ready.Set();
    }

    public ReadOnlySpan<byte> PeekData()
    {
        if (_lastData != null) return _lastData.AsSpan();
        if (_dataQ.TryDequeue(out var b))
        {
            Interlocked.Decrement(ref _queuedData);
            _lastData = b;
            return b;
        }
        return default;
    }
    public void ConsumeData() { _lastData = null; }

    public ReadOnlySpan<byte> PeekAck()
    {
        if (_lastAck != null) return _lastAck.AsSpan();
        if (_ackQ.TryDequeue(out var b)) { Interlocked.Decrement(ref _queuedAck); _lastAck = b; return b; }
        return default;
    }
    public void ConsumeAck() { _lastAck = null; }

    public bool PostCmd(ReadOnlySpan<byte> frameBytes)
    {
        if (_req == null) return false;
        var payload = frameBytes.ToArray();

        /* REQ/REP is strictly synchronous and the socket is not thread-safe, so the
         * send/receive pair must be atomic with respect to other posters. */
        lock (_cmdLock)
        {
            if (_req == null) return false;
            if (Volatile.Read(ref _stopping) != 0 ||
                Volatile.Read(ref _connectionLostRaised) != 0 || !FrameIntegrity.Seal(payload)) return false;
            try
            {
                if (!_req.TrySendFrame(TimeSpan.FromMilliseconds(100), payload)) return false;
                var parts = new System.Collections.Generic.List<byte[]>();
                if (_req.TryReceiveMultipartBytes(TimeSpan.FromSeconds(2), ref parts) && parts.Count == 1)
                {
                    var reply = parts[0];
                    if (FrameIntegrity.Validate(reply) == Interop.OecStatus.Ok && reply.Length >= 38 &&
                        BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(6)) == Interop.OecStreams.Ack &&
                        payload.Length >= 38 && BinaryPrimitives.ReadUInt32LittleEndian(reply.AsSpan(32)) ==
                        BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(34)))
                        return EnqueueAck(reply);
                }
            }
            catch (NetMQException) { }
        }

        /* No reply within the timeout on a heartbeated socket: the peer is gone.
         * A REQ socket that has sent without receiving cannot send again, so the
         * connection is unusable regardless. */
        RaiseConnectionLost("no ACK within 2 s on the control channel");
        return false;
    }

    public void Dispose() => Stop();
}
