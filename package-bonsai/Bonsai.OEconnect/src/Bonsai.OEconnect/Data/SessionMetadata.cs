using System;
using System.Collections.Generic;

namespace Bonsai.OEconnect.Data;

public sealed class ChannelInfo
{
    public uint OriginalIndex { get; init; }
    public string Name { get; init; } = "";
    public string Units { get; init; } = "";
    public double BitVolts { get; init; }
}

public sealed class StreamDescriptor
{
    public uint Generation { get; init; }
    public byte SourceId { get; init; }
    public ushort OpenEphysStreamId { get; init; }
    public double SampleRateHz { get; init; }
    public IReadOnlyList<ChannelInfo> Channels { get; init; } = Array.Empty<ChannelInfo>();
}

public sealed class RecordNodeState
{
    public int NodeId { get; init; }
    public int RecordingNumber { get; init; }
    public string Directory { get; init; } = "";
}

public sealed class RecordingState
{
    public uint RequestCookie { get; init; }
    public uint Generation { get; init; }
    public bool IsAcquiring { get; init; }
    public bool IsRecording { get; init; }
    public string BoardName { get; init; } = "";
    public string Prefix { get; init; } = "";
    public string ParentDirectory { get; init; } = "";
    public IReadOnlyList<RecordNodeState> RecordNodes { get; init; } = Array.Empty<RecordNodeState>();
}

public sealed class StreamClockPoint
{
    public byte SourceId { get; init; }
    public ulong SampleIndex { get; init; }
    public ulong HostQpcTicks { get; init; }
    public double SampleRateHz { get; init; }
    public double ResidualMicroseconds { get; init; }
    public DateTimeOffset ProducerTime { get; init; }
}

public readonly struct ScaledBlock
{
    public ulong SampleIndex { get; }
    public byte SourceId { get; }
    public int NumChannels { get; }
    public int NumSamples { get; }
    public ReadOnlyMemory<double> Samples { get; }
    public IReadOnlyList<ChannelInfo> Channels { get; }
    public ScaledBlock(ulong sampleIndex, byte sourceId, int numChannels, int numSamples,
                       ReadOnlyMemory<double> samples, IReadOnlyList<ChannelInfo> channels)
    {
        if (numChannels < 0 || numSamples < 0 || (long)numChannels * numSamples != samples.Length)
            throw new ArgumentException("Sample length must match channel and sample counts");
        SampleIndex = sampleIndex;
        SourceId = sourceId;
        NumChannels = numChannels;
        NumSamples = numSamples;
        Samples = samples;
        Channels = channels;
    }
}
