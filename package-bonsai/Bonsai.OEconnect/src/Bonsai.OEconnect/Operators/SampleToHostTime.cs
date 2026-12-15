using System;
using System.ComponentModel;
using System.Reactive.Linq;
using Bonsai;
using Bonsai.OEconnect.Data;
using Bonsai.OEconnect.Sessions;

namespace Bonsai.OEconnect.Operators;

/// <summary>
/// Adds <see cref="DateTimeOffset"/> per element using the session's drift fit.
/// </summary>
[Combinator]
[Description(
    "Pairs each RawSamples/FilteredSamples block with the wall-clock time (UTC) of its " +
    "first sample, corrected for clock drift between the acquisition hardware and the " +
    "computer. Gives DateTimeOffset.MinValue for the first second or so, until enough " +
    "clock check points have arrived.")]
[WorkflowElementCategory(ElementCategory.Transform)]
public class SampleToHostTime
{
    [Category("Connection")]
    [Description(CommonText.Endpoint + " Use the same value as the source node feeding this one.")]
    public string Endpoint { get; set; } = string.Empty;

    public IObservable<(RawBlock block, DateTimeOffset time)> Process(IObservable<RawBlock> source)
    {
        return Observable.Defer(() =>
        {
            var session = SessionRegistry.Acquire(Endpoint);
            return source
                .Select(b => (b, session.TrySampleToHostTime(b.SourceId, b.AcquisitionEpoch, b.SampleIndex, out var t)
                                 ? t
                                 : DateTimeOffset.MinValue))
                .Finally(() => SessionRegistry.Release(Endpoint, session));
        });
    }
}
