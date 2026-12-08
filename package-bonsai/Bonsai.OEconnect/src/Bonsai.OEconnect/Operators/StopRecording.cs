using System;
using System.ComponentModel;
using System.Reactive.Linq;
using Bonsai;
using Bonsai.OEconnect.Sessions;
using Bonsai.OEconnect.Interop;

namespace Bonsai.OEconnect.Operators;

[Combinator]
[Description(
    "Tells OpenEphys to stop recording, once per element received, and passes the " +
    "element through after terminal acknowledgement. The request runs on the GUI " +
    "message thread and stops every Record " +
    "Node in the OE signal chain; acquisition itself keeps running.")]
[WorkflowElementCategory(ElementCategory.Sink)]
public class StopRecording
{
    [Description(
        "Which OE session to command. Empty = auto-discovery (newest live " +
        "plugin). Otherwise \"shm://...\" or \"tcp://host:5557|tcp://host:5558\".")]
    public string Endpoint { get; set; } = string.Empty;

    [Description("Maximum time to wait for the command to complete.")]
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);

    public IObservable<TSource> Process<TSource>(IObservable<TSource> source) =>
        CommandOperator.Send(source, Endpoint, OecCmds.StopRecord,
                             () => Array.Empty<byte>(), Timeout);
}
