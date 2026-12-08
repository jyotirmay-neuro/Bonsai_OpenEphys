using System;
using System.Reactive.Linq;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using Bonsai.OEconnect.Data;
using Bonsai.OEconnect.Operators;
using Xunit;

namespace Bonsai.OEconnect.Tests;

public sealed class WindowsX64FactAttribute : FactAttribute
{
    public WindowsX64FactAttribute([CallerFilePath] string? sourceFilePath = null,
                                  [CallerLineNumber] int sourceLineNumber = 0)
        : base(sourceFilePath, sourceLineNumber)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ||
            RuntimeInformation.ProcessArchitecture != Architecture.X64)
            Skip = "OpenCV.Net native matrix fixture requires Windows x64";
    }
}

public class ToMatTests
{
    [WindowsX64Fact]
    public void RawAndScaledMatricesPreserveChannelRowsWithOddSampleCount()
    {
        var values = new short[] { 1, 2, 3, 100, 200, 300 };
        var channels = new[] {
            new ChannelInfo { Name = "a", Units = "uV", BitVolts = 0.5 },
            new ChannelInfo { Name = "b", Units = "mV", BitVolts = 0.002 }
        };
        var raw = new RawBlock(0, 0, 0, 2, 3, values, 0, channels, 1);
        using var matrix = new ToMat().Process(Observable.Return(raw)).Wait();
        var row = new short[3];
        for (int i = 0; i < 2; ++i)
        {
            Marshal.Copy(IntPtr.Add(matrix.Data, i * matrix.Step), row, 0, 3);
            Assert.Equal((System.Collections.Generic.IEnumerable<short>)new ArraySegment<short>(values, i * 3, 3), row);
        }
        using var scaled = new ToMat().Process(new ToMicrovolts().Process(Observable.Return(raw))).Wait();
        var doubles = new double[3];
        Marshal.Copy(scaled.Data, doubles, 0, 3);
        Assert.Equal(new double[] { 0.5, 1, 1.5 }, doubles);
        Marshal.Copy(IntPtr.Add(scaled.Data, scaled.Step), doubles, 0, 3);
        Assert.Equal(new double[] { 200, 400, 600 }, doubles);
        using var single = new ToMat().Process(Observable.Return(
            new RawBlock(0, 0, 0, 1, 3, new short[] { 7, 8, 9 }))).Wait();
        Marshal.Copy(single.Data, row, 0, 3);
        Assert.Equal(new short[] { 7, 8, 9 }, row);
    }

    [Fact]
    public void MatrixRejectsMismatchedPublicBlockGeometryBeforeNativeAllocation()
    {
        var malformed = new RawBlock(0, 0, 0, 2, 3, new short[2]);
        Assert.Throws<InvalidOperationException>(() =>
            new ToMat().Process(Observable.Return(malformed)).Wait());
    }
}
