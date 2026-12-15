using System;
using System.Collections.Generic;
using Bonsai.OEconnect.Transport;

namespace Bonsai.OEconnect.Sessions;

internal static class SessionRegistry
{
    private static readonly object _lock = new();
    private static readonly Dictionary<string, Session> _sessions = new();

    public static Session Acquire(string endpoint)
    {
        lock (_lock)
        {
            var resolved = ResolveEndpoint(endpoint);
            if (resolved.StartsWith("shm://", StringComparison.Ordinal))
                resolved = resolved.Substring(6);
            if (_sessions.TryGetValue(resolved, out var existing))
            {
                existing.AddRef();
                return existing;
            }
            ITransportClient client = resolved.StartsWith("tcp://", StringComparison.Ordinal)
                ? new ZmqClient()
                : (ITransportClient)new ShmemClient();
            if (!client.Start(resolved))
            {
                client.Dispose();
                throw new Data.OpenEphysConnectionException(client.Name, resolved, 0,
                    $"Failed to start transport for endpoint '{resolved}'.");
            }

            /* Liveness gate for shared memory: a crashed producer can leave a
             * mappable-but-dead region behind. The producer refreshes
             * producer_heartbeat_ns ~1 Hz; reject anything staler than 5 s. */
            if (client is ShmemClient && !IsProducerAlive(client))
            {
                client.Stop();
                throw new Data.OpenEphysConnectionException(client.Name, resolved, 0,
                    $"Shared-memory region '{resolved}' has no live producer (stale heartbeat).");
            }

            var session = new Session(client, resolved);
            session.StartReader();
            session.AddRef();
            _sessions[resolved] = session;
            return session;
        }
    }

    public static void Release(string endpoint, Session session)
    {
        lock (_lock)
        {
            if (session.Release() == 0 &&
                _sessions.TryGetValue(session.Endpoint, out var s) &&
                ReferenceEquals(s, session))
            {
                _sessions.Remove(session.Endpoint);
                session.Dispose();
            }
        }
    }

    private const int HeartbeatMaxAgeSeconds = 5;

    internal static bool IsProducerAlive(ITransportClient client)
    {
        ulong hb = client.ProducerHeartbeatNs;
        /* Zero means the producer never stamped a heartbeat — a legacy producer
         * or one that hasn't published yet. We can't prove it's dead, so allow
         * it. Only a NON-zero but stale value is positive evidence of a crash. */
        if (hb == 0) return true;
        ulong nowNs = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000UL;
        ulong ageNs = nowNs > hb ? nowNs - hb : hb - nowNs;  /* skew-tolerant */
        return ageNs <= (ulong)HeartbeatMaxAgeSeconds * 1_000_000_000UL;
    }

    /// <summary>
    /// Parses "node:101" (or a bare "101") into a BonLink node id. Returns null
    /// for any other endpoint form.
    /// </summary>
    internal static int? ParseNodeEndpoint(string endpoint)
    {
        var text = endpoint.Trim();
        if (text.StartsWith("node:", StringComparison.OrdinalIgnoreCase))
            text = text.Substring(5).Trim();
        else if (text.Length == 0 || !char.IsDigit(text[0]))
            return null;
        return int.TryParse(text, System.Globalization.NumberStyles.None,
                            System.Globalization.CultureInfo.InvariantCulture, out var id) && id > 0
            ? id
            : throw new ArgumentException(
                $"Endpoint '{endpoint}' is not valid: use node:<id>, where <id> is the number " +
                "in the BonLink node's title bar in Open Ephys.", nameof(endpoint));
    }

    internal static string ResolveEndpoint(string endpoint)
    {
        int? nodeId = string.IsNullOrWhiteSpace(endpoint) ? null : ParseNodeEndpoint(endpoint);
        if (!string.IsNullOrWhiteSpace(endpoint) && nodeId is null) return endpoint.Trim();
        /* Auto-discovery: scan sidecar dir for the newest session pointer
         * (optionally of one node). Liveness is verified post-connect via the
         * shm heartbeat, not here. */
        var dir = SidecarDiscovery.Dir();
        var freshest = SidecarDiscovery.FindNewest(dir, nodeId);
        if (freshest is null)
            throw new Data.OpenEphysConnectionException("Auto", endpoint ?? "", 0,
                nodeId is null
                    ? "No running BonLink node found. Is Open Ephys open with a BonLink node in its signal chain?"
                    : $"No running BonLink node with id {nodeId} found. Check the number in the node's title bar in Open Ephys.");
        /* Prefer shmem on same OS. */
        return string.IsNullOrEmpty(freshest.Value.Shm)
            ? freshest.Value.Zmq
            : freshest.Value.Shm;
    }
}
