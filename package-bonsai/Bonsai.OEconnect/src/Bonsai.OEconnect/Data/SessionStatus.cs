namespace Bonsai.OEconnect.Data;

public sealed class SessionStatus
{
    public bool HasRecordingState { get; init; }
    public bool IsAcquiring { get; init; }
    public bool IsRecording { get; init; }
    public string RecordingDirectory { get; init; } = "";
    public string RecordingPrefix { get; init; } = "";
    public bool   IsConnected { get; init; }
    public string Transport   { get; init; } = "-";
    public string BoardName   { get; init; } = "-";
    public long   FrameCount  { get; init; }
    public long   DropCount   { get; init; }
    public double EstimatedLagMs { get; init; }

    /* Populated when the plugin sends an ERROR frame (spec §3.1). Zero / empty
     * otherwise. See OecErrors for the code values. */
    public ushort LastErrorCode { get; init; }
    public string LastErrorMessage { get; init; } = string.Empty;

    /// <summary>Frames rejected by magic/version validation (spec §2.6).</summary>
    public long InvalidFrameCount { get; init; }

    /// <summary>Times the clock fit diverged and its window was reset (spec §2.5).</summary>
    public long DriftResetCount { get; init; }

    /* Remote protocol version, populated when a HELLO frame is received.
     * Falls back to v1.0 if the remote never sends HELLO within 2 s (see
     * spec/oec-protocol-v1.md §8.3). */
    public ushort RemoteProtocolMajor { get; init; }
    public ushort RemoteProtocolMinor { get; init; }
    public uint   RemotePluginVersion { get; init; }
    public uint   RemoteLibVersion    { get; init; }
    public bool   ProtocolNegotiated  { get; init; }

    /// <summary>One readable line: connection, acquisition state and data counts.</summary>
    public override string ToString() =>
        (IsConnected ? $"connected via {Transport}" : "not connected") +
        (IsRecording ? ", recording" : IsAcquiring ? ", acquiring" : ", idle") +
        $", {FrameCount} messages, {DropCount} dropped" +
        (LastErrorCode != 0 ? $", last error {LastErrorCode}: {LastErrorMessage}" : "");
}

public sealed class OpenEphysConnectionException : System.Exception
{
    public string Transport { get; }
    public string Endpoint { get; }
    public long LastDropCount { get; }
    public OpenEphysConnectionException(string transport, string endpoint, long drops, string message)
        : base(message) { Transport = transport; Endpoint = endpoint; LastDropCount = drops; }
}
