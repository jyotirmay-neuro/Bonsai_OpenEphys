using System.Buffers.Binary;
using Bonsai.OEconnect.Interop;
using Bonsai.OEconnect.Transport;
using Xunit;

namespace Bonsai.OEconnect.Tests;

public class ZmqQueueTests
{
    [Fact]
    public void SlowConsumerKeepsBoundedQueueAndObservesTheGap()
    {
        using var client = new ZmqClient();
        for (int i = 0; i < 4097; ++i)
            client.EnqueueData(new byte[32]);

        int received = 0;
        while (!client.PeekData().IsEmpty)
        {
            Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(client.PeekData().Slice(28)));
            client.ConsumeData();
            ++received;
        }
        Assert.Equal(4096, received);

        client.EnqueueData(new byte[32]);
        Assert.Equal(OecFlags.LostData,
            BinaryPrimitives.ReadUInt16LittleEndian(client.PeekData().Slice(28)));
        client.ConsumeData();
        client.EnqueueData(new byte[32]);
        Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(client.PeekData().Slice(28)));
    }
}
