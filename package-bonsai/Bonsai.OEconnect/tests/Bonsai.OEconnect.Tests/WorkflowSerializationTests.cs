using System;
using System.IO;
using System.Xml.Serialization;
using Bonsai.OEconnect.Data;
using Bonsai.OEconnect.Operators;
using Xunit;

namespace Bonsai.OEconnect.Tests;

/// <summary>
/// Bonsai saves node properties with XmlSerializer. TimeSpan has no XML form there, so
/// a Timeout used to be saved as an empty element and came back as zero on load.
/// </summary>
public class WorkflowSerializationTests
{
    static T RoundTrip<T>(T value)
    {
        var serializer = new XmlSerializer(typeof(T));
        using var writer = new StringWriter();
        serializer.Serialize(writer, value);
        Assert.Contains("<Timeout>PT2.5S</Timeout>", writer.ToString());
        using var reader = new StringReader(writer.ToString());
        return (T)serializer.Deserialize(reader)!;
    }

    static readonly TimeSpan Custom = TimeSpan.FromSeconds(2.5);

    [Fact]
    public void TimeoutSurvivesSaveAndLoad()
    {
        Assert.Equal(Custom, RoundTrip(new StartAcquisition { Timeout = Custom }).Timeout);
        Assert.Equal(Custom, RoundTrip(new StopAcquisition { Timeout = Custom }).Timeout);
        Assert.Equal(Custom, RoundTrip(new GetState { Timeout = Custom }).Timeout);
        Assert.Equal(Custom, RoundTrip(new PulseTtl { Timeout = Custom }).Timeout);
        Assert.Equal(Custom, RoundTrip(new SetTtl { Timeout = Custom }).Timeout);
        Assert.Equal(Custom, RoundTrip(new StartRecording { Timeout = Custom }).Timeout);
        Assert.Equal(Custom, RoundTrip(new StopRecording { Timeout = Custom }).Timeout);
        Assert.Equal(Custom, RoundTrip(new RecordWhileRunning { Timeout = Custom }).Timeout);
    }

    [Fact]
    public void DataTypesPrintReadably()
    {
        Assert.Equal("TTL line 2 rising at sample 40",
                     new TtlEvent { Line = 2, Edge = 1, SampleIndex = 40 }.ToString());
        Assert.Equal("spike electrode 3 unit 1 at sample 7",
                     new SpikeEvent { ElectrodeId = 3, UnitId = 1, SampleIndex = 7 }.ToString());
        Assert.Equal("not connected, idle, 0 messages, 0 dropped", new SessionStatus().ToString());
        // Default values must print without throwing: Bonsai shows whatever arrives.
        Assert.NotNull(default(ScaledBlock).ToString());
        Assert.NotNull(default(RawBlock).ToString());
        Assert.NotNull(default(SyncPoint).ToString());
    }

    [Fact]
    public void RecordingStateNamesTheFolderBeingWritten()
    {
        var state = new RecordingState
        {
            IsAcquiring = true, IsRecording = true,
            RecordNodes = new[] { new RecordNodeState { NodeId = 103, RecordingNumber = 0, Directory = "D" } },
        };
        Assert.Equal("recording; Record Node 103 writing recording1 under D", state.ToString());
    }
}
