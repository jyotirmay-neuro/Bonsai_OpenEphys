using System;
using System.ComponentModel;
using Bonsai;
using Bonsai.OEconnect.Data;

namespace Bonsai.OEconnect.Operators;

[Combinator]
[Description(
    "Digital (TTL) edges seen by Open Ephys before BonLink - e.g. the acquisition board's " +
    "digital inputs - with line, rising/falling and sample number. Needs \"Send TTL events\" " +
    "on in BonLink. Pulses that Bonsai itself sends (SetTtl, PulseTtl) are recorded by " +
    "Open Ephys but do not come back through this node.")]
[WorkflowElementCategory(ElementCategory.Source)]
public class TtlEvents : SessionSource<TtlEvent>
{
    public IObservable<TtlEvent> Process() => Subscribe(s => s.TtlSubject);
}
