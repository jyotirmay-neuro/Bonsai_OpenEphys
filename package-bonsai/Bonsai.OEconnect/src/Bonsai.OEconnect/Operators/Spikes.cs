using System;
using System.ComponentModel;
using Bonsai;
using Bonsai.OEconnect.Data;

namespace Bonsai.OEconnect.Operators;

[Combinator]
[Description(
    "Spikes detected in Open Ephys, one event per spike: electrode, sorted unit, sample " +
    "number and waveform. Needs a Spike Detector (or sorter) BEFORE BonLink in Open " +
    "Ephys and \"Send spikes\" on in BonLink - BonLink forwards spikes, it does not detect them.")]
[WorkflowElementCategory(ElementCategory.Source)]
public class Spikes : SessionSource<SpikeEvent>
{
    public IObservable<SpikeEvent> Process() => Subscribe(s => s.SpikeSubject);
}
