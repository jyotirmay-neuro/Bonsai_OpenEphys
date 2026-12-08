namespace Bonsai.OEconnect.Transport;

internal interface IWaitableTransportClient
{
    /// <summary>Wait for data or ACK readiness. Timeout also supports legacy peers.
    /// Always recheck both queues afterwards; notifications are advisory.</summary>
    bool WaitForData(int timeoutMilliseconds);
}
