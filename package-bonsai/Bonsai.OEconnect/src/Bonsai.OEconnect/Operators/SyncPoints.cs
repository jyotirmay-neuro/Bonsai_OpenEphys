using System;
using System.ComponentModel;
using Bonsai;
using Bonsai.OEconnect.Data;

namespace Bonsai.OEconnect.Operators;

[Combinator]
[Description(
    "About once per second: an Open Ephys sample number paired with the clock time on " +
    "the Open Ephys computer, plus every stream's channel count and sample rate. Use it " +
    "to check that data is flowing, or for custom clock alignment (SampleToHostTime " +
    "already does the alignment for you).")]
[WorkflowElementCategory(ElementCategory.Source)]
public class SyncPoints : SessionSource<SyncPoint>
{
    public IObservable<SyncPoint> Process() => Subscribe(s => s.SyncSubject);
}
