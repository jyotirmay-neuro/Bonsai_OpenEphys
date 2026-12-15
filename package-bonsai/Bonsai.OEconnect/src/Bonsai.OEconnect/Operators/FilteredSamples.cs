using System;
using System.ComponentModel;
using System.Reactive.Linq;
using Bonsai;
using Bonsai.OEconnect.Data;

namespace Bonsai.OEconnect.Operators;

[Combinator]
[Description(
    "Same as RawSamples, but receives the BonLink node whose Stream label is Filtered. " +
    "BonLink does not filter: put a filter (e.g. Bandpass Filter) before that BonLink " +
    "node in Open Ephys.")]
[WorkflowElementCategory(ElementCategory.Source)]
public class FilteredSamples : SessionSource<RawBlock>
{
    [DefaultValue(-1)]
    [Category("Data"), Description(CommonText.SourceId)]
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
