using System;
using System.ComponentModel;
using System.Reactive.Linq;
using Bonsai;
using Bonsai.OEconnect.Interop;
using Bonsai.OEconnect.Sessions;

namespace Bonsai.OEconnect.Operators;

internal static class CommandOperator
{
    internal static IObservable<T> Send<T>(IObservable<T> source, string endpoint,
        ushort command, Func<byte[]> arguments, TimeSpan timeout) => Observable.Defer(() =>
    {
        var session = SessionRegistry.Acquire(endpoint);
        return source.Select(value => Observable.FromAsync(async cancellation =>
        {
            await session.SendCommandAsync(command, arguments(), timeout, cancellation).ConfigureAwait(false);
            return value;
        })).Concat().Finally(() => SessionRegistry.Release(endpoint, session));
    });
}

[Combinator, WorkflowElementCategory(ElementCategory.Sink)]
[Description("Starts acquisition through the GUI and passes each input after the command completes. Errors reach OnError.")]
public class StartAcquisition
{
    public string Endpoint { get; set; } = "";
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);
    public IObservable<T> Process<T>(IObservable<T> source) =>
        CommandOperator.Send(source, Endpoint, OecCmds.StartAcq, () => Array.Empty<byte>(), Timeout);
}

[Combinator, WorkflowElementCategory(ElementCategory.Sink)]
[Description("Stops acquisition through the GUI, retaining the idle control connection for later restart.")]
public class StopAcquisition
{
    public string Endpoint { get; set; } = "";
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);
    public IObservable<T> Process<T>(IObservable<T> source) =>
        CommandOperator.Send(source, Endpoint, OecCmds.StopAcq, () => Array.Empty<byte>(), Timeout);
}

[Combinator, WorkflowElementCategory(ElementCategory.Sink)]
[Description("Requests a fresh GUI state snapshot. Subscribe to RecordingStates to observe the response.")]
public class GetState
{
    public string Endpoint { get; set; } = "";
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);
    public IObservable<T> Process<T>(IObservable<T> source) =>
        CommandOperator.Send(source, Endpoint, OecCmds.GetState, () => Array.Empty<byte>(), Timeout);
}
