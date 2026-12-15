using System;
using System.ComponentModel;
using System.Reactive.Linq;
using System.Threading;
using Bonsai;
using Bonsai.OEconnect.Data;

namespace Bonsai.OEconnect.Operators;

[Combinator]
[Description(
    "Connection health, once per second: connected or not, transport, whether Open " +
    "Ephys is acquiring/recording, messages received (FrameCount) and lost (DropCount), " +
    "and the delay behind real time. Healthy = FrameCount rising and DropCount at 0. " +
    "Open its visualizer as a quick connection check.")]
[WorkflowElementCategory(ElementCategory.Source)]
public class OpenEphysSession : SessionSource<SessionStatus>
{
    public IObservable<SessionStatus> Process()
    {
        return Subscribe(session =>
            Observable.Interval(TimeSpan.FromSeconds(1))
                .Select(_ => new SessionStatus
                {
                    IsConnected = session.Transport.IsConnected,
                    Transport = session.Transport.Name,
                    BoardName = session.Recording?.BoardName ?? "-",
                    HasRecordingState = session.Recording != null,
                    IsAcquiring = session.Recording?.IsAcquiring ?? false,
                    IsRecording = session.Recording?.IsRecording ?? false,
                    RecordingDirectory = session.Recording?.ParentDirectory ?? "",
                    RecordingPrefix = session.Recording?.Prefix ?? "",
                    FrameCount = Interlocked.Read(ref session.FrameCount),
                    DropCount  = Interlocked.Read(ref session.DropCount),
                    InvalidFrameCount = Interlocked.Read(ref session.InvalidFrameCount),
                    DriftResetCount   = Interlocked.Read(ref session.DriftResetCount),
                    EstimatedLagMs = session.EstimatedLagMs
                }));
    }
}
