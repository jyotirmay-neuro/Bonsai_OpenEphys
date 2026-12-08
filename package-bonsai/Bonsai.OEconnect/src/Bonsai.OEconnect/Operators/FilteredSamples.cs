using System;
using System.ComponentModel;
using System.Reactive.Linq;
using Bonsai;
using Bonsai.OEconnect.Data;

namespace Bonsai.OEconnect.Operators;

[Combinator]
[Description(
    "Streams the FILTERED_BLOCK stream from OpenEphys. The plugin does not filter " +
    "anything itself - it forwards whatever the upstream OE signal chain already " +
    "produced, so put a Bandpass Filter node BEFORE OEconnect for this to differ " +
    "from RawSamples. Set Stream label to Filtered in the " +
    "plugin editor to route this node here. Same int16 ADC-count format and " +
    "buffer-lifetime rules as RawSamples.")]
[WorkflowElementCategory(ElementCategory.Source)]
public class FilteredSamples : SessionSource<RawBlock>
{
    [DefaultValue(-1)]
    [Description("Open Ephys stream source id to receive. Use -1 to receive all streams.")]
    public int SourceId { get; set; } = -1;

    public IObservable<RawBlock> Process()
    {
        int sourceId = SourceId;
        if (sourceId < -1 || sourceId > 255)
            throw new ArgumentOutOfRangeException(nameof(SourceId));
        return Subscribe(s => s.FilteredSubject)
            .Where(block => sourceId < 0 || block.SourceId == sourceId);
    }
}
