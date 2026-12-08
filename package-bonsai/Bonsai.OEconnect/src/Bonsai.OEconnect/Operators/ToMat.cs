using System;
using System.ComponentModel;
using System.Reactive.Linq;
using Bonsai;
using Bonsai.OEconnect.Data;
using OpenCV.Net;

namespace Bonsai.OEconnect.Operators;

/// <summary>
/// Converts <see cref="RawBlock"/> into a Bonsai.Dsp <see cref="Mat"/> (rows = channels, cols = samples).
/// Both the decoded input and the output own their sample storage.
/// </summary>
[Combinator]
[Description(
    "Converts a RawBlock into an OpenCV Mat (rows = channels, cols = samples, " +
    "depth = S16) so it can be plotted or processed by the Bonsai.Dsp operators. " +
    "This is the node to attach a visualizer to: right-click it and choose a " +
    "matrix/waveform visualizer to watch the signal live. The Mat owns a fresh " +
    "copy. RawBlock values are int16 ADC counts; pass through ToMicrovolts first " +
    "for an F64 matrix in microvolts.")]
[WorkflowElementCategory(ElementCategory.Transform)]
public class ToMat
{
    public IObservable<Mat> Process(IObservable<ScaledBlock> source) => source.Select(block =>
    {
        return Copy(block.Samples, block.NumChannels, block.NumSamples, Depth.F64);
    });
    public IObservable<Mat> Process(IObservable<RawBlock> source)
    {
        return source.Select(b =>
        {
            return Copy(b.Samples, b.NumChannels, b.NumSamples, Depth.S16);
        });
    }

    private static unsafe Mat Copy<T>(ReadOnlyMemory<T> samples, int rows, int columns, Depth depth)
        where T : unmanaged
    {
        if (rows <= 0 || columns <= 0 || (long)rows * columns != samples.Length)
            throw new InvalidOperationException("Sample geometry does not match the matrix dimensions");
        var mat = new Mat(rows, columns, depth, 1);
        try
        {
            int bytes = checked(columns * sizeof(T));
            // CvMat may pad rows, especially S16 blocks with an odd sample
            // count. Respect its byte stride rather than copying flat storage.
            fixed (T* source = samples.Span)
                for (int row = 0; row < rows; ++row)
                    Buffer.MemoryCopy(source + row * columns,
                        (byte*)mat.Data.ToPointer() + (long)row * mat.Step,
                        mat.Step, bytes);
            return mat;
        }
        catch { mat.Dispose(); throw; }
    }
}
