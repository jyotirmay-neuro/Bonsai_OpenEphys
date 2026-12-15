using System;
using System.ComponentModel;
using System.Reactive.Linq;
using Bonsai;
using Bonsai.OEconnect.Data;

namespace Bonsai.OEconnect.Operators;

[Combinator]
[Description(
    "Live continuous signal from Open Ephys, as blocks of samples (all selected channels " +
    "x a few ms). Values are raw ADC counts: add ToMicrovolts for µV, then ToMat to plot " +
    "or process with Bonsai.Dsp. Receives what BonLink sends with Stream label = Raw.")]
[WorkflowElementCategory(ElementCategory.Source)]
public class RawSamples : SessionSource<RawBlock>
{
    [DefaultValue(-1)]
    [Category("Data"), Description(CommonText.SourceId)]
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
