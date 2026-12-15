using System;
using System.ComponentModel;
using System.Linq;
using System.Reactive.Linq;
using Bonsai;
using Bonsai.OEconnect.Data;

namespace Bonsai.OEconnect.Operators;

[Combinator, WorkflowElementCategory(ElementCategory.Source)]
[Description("Channel list of every Open Ephys stream: names, units, ADC-to-volts scaling and original channel numbers. Emits again whenever the channel setup changes.")]
public class ChannelMetadata : SessionSource<StreamDescriptor>
{
    public IObservable<StreamDescriptor> Process() => Subscribe(session => session.MetadataSubject);
}

[Combinator, WorkflowElementCategory(ElementCategory.Source)]
[Description("Open Ephys state whenever it changes (and after GetState): acquiring or not, recording or not, recording folder, prefix and each Record Node's folder and recording number.")]
public class RecordingStates : SessionSource<RecordingState>
{
    public IObservable<RecordingState> Process() => Subscribe(session => session.RecordingSubject);
}

[Combinator, WorkflowElementCategory(ElementCategory.Source)]
[Description("Per-stream clock check points: an Open Ephys sample number, the matching time, the stream's sample rate and how well the clock model fits (residual, µs). For timing diagnostics.")]
public class StreamClocks : SessionSource<StreamClockPoint>
{
    public IObservable<StreamClockPoint> Process() => Subscribe(session => session.ClockSubject);
}

[Combinator, WorkflowElementCategory(ElementCategory.Transform)]
[Description("Converts RawSamples/FilteredSamples blocks from ADC counts to each channel's own units (µV, mV, V...). Emits nothing until the channel list has arrived (normally within a second).")]
public class ToPhysicalUnits
{
    public IObservable<ScaledBlock> Process(IObservable<RawBlock> source) =>
        source.Where(block => block.NumChannels > 0 && block.Channels.Count == block.NumChannels)
              .Select(block => SampleScaling.Convert(block, false));
}

[Combinator, WorkflowElementCategory(ElementCategory.Transform)]
[Description("Converts RawSamples/FilteredSamples blocks to microvolts (µV). Fails on channels that are not voltages (e.g. accelerometer channels: select channels in BonLink). Emits nothing until the channel list has arrived.")]
public class ToMicrovolts
{
    public IObservable<ScaledBlock> Process(IObservable<RawBlock> source) =>
        source.Where(block => block.NumChannels > 0 && block.Channels.Count == block.NumChannels)
              .Select(block => SampleScaling.Convert(block, true));
}

internal static class SampleScaling
{
    internal static ScaledBlock Convert(RawBlock block, bool microvolts)
    {
        if (block.Channels.Count != block.NumChannels ||
            (long)block.NumChannels * block.NumSamples != block.Samples.Length)
            throw new InvalidOperationException("Channel metadata does not match the sample geometry");
        var samples = new double[block.Samples.Length];
        var channels = block.Channels.ToArray();
        for (int channel = 0; channel < block.NumChannels; ++channel)
        {
            var metadata = channels[channel];
            double factor = metadata.BitVolts;
            if (double.IsNaN(factor) || double.IsInfinity(factor) || factor <= 0)
                throw new InvalidOperationException("Channel ADC scaling must be finite and positive");
            if (microvolts)
            {
                string unit = metadata.Units.Trim().Replace('µ', 'u').Replace('μ', 'u').ToLowerInvariant();
                factor *= unit switch {
                    "uv" => 1, "mv" => 1000, "v" => 1000000,
                    _ => throw new InvalidOperationException($"Channel '{metadata.Name}' has non-voltage units '{metadata.Units}'")
                };
                channels[channel] = new ChannelInfo {
                    OriginalIndex = metadata.OriginalIndex, Name = metadata.Name,
                    Units = "uV", BitVolts = factor
                };
            }
            for (int sample = 0; sample < block.NumSamples; ++sample)
            {
                int index = channel * block.NumSamples + sample;
                double value = block.Samples.Span[index] * factor;
                if (double.IsInfinity(value)) throw new OverflowException("Scaled sample exceeds the numeric range");
                samples[index] = value;
            }
        }
        return new ScaledBlock(block.SampleIndex, block.SourceId, block.NumChannels,
                               block.NumSamples, samples, Array.AsReadOnly(channels));
    }
}
