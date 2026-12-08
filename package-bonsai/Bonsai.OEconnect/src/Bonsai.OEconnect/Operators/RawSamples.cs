using System;
using System.ComponentModel;
using System.Reactive.Linq;
using Bonsai;
using Bonsai.OEconnect.Data;

namespace Bonsai.OEconnect.Operators;

[Combinator]
[Description(
    "Streams continuous broadband samples from OpenEphys, one or more RawBlocks per " +
    "DataStream per acquisition callback. Large callbacks are split by sample. A " +
    "multi-stream source (Neuropixels AP 30 kHz + LFP 2.5 kHz) interleaves blocks " +
    "with different SourceId, channel counts and sample clocks - filter on SourceId " +
    "to isolate one, and look it up in SyncPoints.Streams for its rate. Samples are int16 " +
    "ADC counts in channel-major order. ToMicrovolts uses channel calibration " +
    "and units; ToMat enables Bonsai.Dsp visualization. Decoded blocks own their " +
    "storage and remain valid after OnNext returns.")]
[WorkflowElementCategory(ElementCategory.Source)]
public class RawSamples : SessionSource<RawBlock>
{
    [DefaultValue(-1)]
    [Description("Open Ephys stream source id to receive. Use -1 to receive all streams.")]
    public int SourceId { get; set; } = -1;

    public IObservable<RawBlock> Process()
    {
        int sourceId = SourceId;
        if (sourceId < -1 || sourceId > 255)
            throw new ArgumentOutOfRangeException(nameof(SourceId));
        return Subscribe(s => s.RawSubject)
            .Where(block => sourceId < 0 || block.SourceId == sourceId);
    }
}
