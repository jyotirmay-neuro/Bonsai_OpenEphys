using System;
using System.IO;
using Bonsai.OEconnect.Sessions;
using Xunit;

namespace Bonsai.OEconnect.Tests;

public class EndpointResolutionTests
{
    [Theory]
    [InlineData("node:101", 101)]
    [InlineData("NODE: 7", 7)]
    [InlineData(" 102 ", 102)]
    public void NodeEndpointsParse(string endpoint, int expected) =>
        Assert.Equal(expected, SessionRegistry.ParseNodeEndpoint(endpoint));

    [Theory]
    [InlineData("shm://Local\\oec.0123")]
    [InlineData("Local\\oec.0123")]
    [InlineData("tcp://127.0.0.1:5557|tcp://127.0.0.1:5558")]
    public void OtherEndpointsAreNotNodeIds(string endpoint) =>
        Assert.Null(SessionRegistry.ParseNodeEndpoint(endpoint));

    [Theory]
    [InlineData("node:")]
    [InlineData("node:abc")]
    [InlineData("node:-3")]
    [InlineData("0")]
    public void MalformedNodeEndpointsExplainTheFormat(string endpoint)
    {
        var error = Assert.Throws<ArgumentException>(() => SessionRegistry.ParseNodeEndpoint(endpoint));
        Assert.Contains("node:<id>", error.Message);
    }

    [Fact]
    public void DiscoveryCanSelectOneNode()
    {
        var dir = Path.Combine(Path.GetTempPath(), "oec-discovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            static string Sidecar(int node, string shm, ulong started) =>
                $"{{\"pid\":1,\"node_id\":{node},\"shm_region\":\"{shm}\"," +
                $"\"zmq_fallback_endpoint\":\"\",\"started_unix_ns\":{started}}}";
            File.WriteAllText(Path.Combine(dir, "a.json"), Sidecar(101, "raw-old", 1));
            File.WriteAllText(Path.Combine(dir, "b.json"), Sidecar(101, "raw-new", 3));
            File.WriteAllText(Path.Combine(dir, "c.json"), Sidecar(102, "filtered", 5));

            Assert.Equal("filtered", SidecarDiscovery.FindNewest(dir)!.Value.Shm);
            Assert.Equal("raw-new", SidecarDiscovery.FindNewest(dir, 101)!.Value.Shm);
            Assert.Equal("filtered", SidecarDiscovery.FindNewest(dir, 102)!.Value.Shm);
            Assert.Null(SidecarDiscovery.FindNewest(dir, 103));
        }
        finally { Directory.Delete(dir, true); }
    }
}
