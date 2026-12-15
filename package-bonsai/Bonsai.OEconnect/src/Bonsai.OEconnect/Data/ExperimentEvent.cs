using System;

namespace Bonsai.OEconnect.Data;

/// <summary>
/// One row of an experiment log, produced by the MarkEvent node. Every property is
/// a plain value so CsvWriter can write the row as it is.
/// </summary>
public sealed class ExperimentEvent
{
    /// <summary>The MarkEvent node's Label, e.g. "stimulus" or "heartbeat".</summary>
    public string Label { get; init; } = "";

    /// <summary>1 for the first event this node marked, 2 for the next, and so on.</summary>
    public long Count { get; init; }

    /// <summary>Host (Bonsai computer) time at which the event was marked.</summary>
    public DateTimeOffset HostTime { get; init; }

    /// <summary>
    /// Open Ephys sample number current when the event was marked: the sample that
    /// follows the newest continuous block Bonsai has received for the chosen
    /// stream. -1 if no continuous data has arrived (for example when "Send
    /// continuous" is off in BonLink). Compare with sample numbers in the
    /// Open Ephys recording; precision is about one acquisition block.
    /// </summary>
    public long SampleIndex { get; init; }

    /// <summary>Sample rate of that stream in Hz, or NaN before channel metadata arrives.</summary>
    public double SampleRateHz { get; init; }

    /// <summary>The input value that triggered the event, as text.</summary>
    public string Value { get; init; } = "";

    /// <summary>One readable line: label, count and times.</summary>
    public override string ToString() =>
        $"{Label} #{Count} at {HostTime:HH:mm:ss.fff}, sample {SampleIndex}";
}
