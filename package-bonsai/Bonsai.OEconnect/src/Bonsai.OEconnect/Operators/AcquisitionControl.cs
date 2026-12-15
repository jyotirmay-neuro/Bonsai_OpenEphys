using System;
using System.Xml;
using System.Xml.Serialization;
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
[Description(
    "Presses Play in Open Ephys (starts acquisition) each time an input arrives, then " +
    "passes the input on once Open Ephys confirms. A failure stops the workflow with an error.")]
public class StartAcquisition
{
    [Category("Connection"), Description(CommonText.Endpoint)]
    public string Endpoint { get; set; } = "";

    [Category("Connection"), Description(CommonText.Timeout)]
    [XmlIgnore]
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>XML form of <see cref="Timeout"/>; TimeSpan itself does not serialize.</summary>
    [Browsable(false), XmlElement(nameof(Timeout))]
    public string TimeoutXml
    {
        get => XmlConvert.ToString(Timeout);
        set => Timeout = XmlConvert.ToTimeSpan(value);
    }

    public IObservable<T> Process<T>(IObservable<T> source) =>
        CommandOperator.Send(source, Endpoint, OecCmds.StartAcq, () => Array.Empty<byte>(), Timeout);
}

[Combinator, WorkflowElementCategory(ElementCategory.Sink)]
[Description(
    "Stops acquisition in Open Ephys each time an input arrives, then passes the input on " +
    "once Open Ephys confirms. Bonsai stays connected, so StartAcquisition can restart it.")]
public class StopAcquisition
{
    [Category("Connection"), Description(CommonText.Endpoint)]
    public string Endpoint { get; set; } = "";

    [Category("Connection"), Description(CommonText.Timeout)]
    [XmlIgnore]
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>XML form of <see cref="Timeout"/>; TimeSpan itself does not serialize.</summary>
    [Browsable(false), XmlElement(nameof(Timeout))]
    public string TimeoutXml
    {
        get => XmlConvert.ToString(Timeout);
        set => Timeout = XmlConvert.ToTimeSpan(value);
    }

    public IObservable<T> Process<T>(IObservable<T> source) =>
        CommandOperator.Send(source, Endpoint, OecCmds.StopAcq, () => Array.Empty<byte>(), Timeout);
}

[Combinator, WorkflowElementCategory(ElementCategory.Sink)]
[Description(
    "Asks Open Ephys to report its current state (acquiring, recording, folders) each time " +
    "an input arrives. The answer comes out of a RecordingStates node, not this one.")]
public class GetState
{
    [Category("Connection"), Description(CommonText.Endpoint)]
    public string Endpoint { get; set; } = "";

    [Category("Connection"), Description(CommonText.Timeout)]
    [XmlIgnore]
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>XML form of <see cref="Timeout"/>; TimeSpan itself does not serialize.</summary>
    [Browsable(false), XmlElement(nameof(Timeout))]
    public string TimeoutXml
    {
        get => XmlConvert.ToString(Timeout);
        set => Timeout = XmlConvert.ToTimeSpan(value);
    }

    public IObservable<T> Process<T>(IObservable<T> source) =>
        CommandOperator.Send(source, Endpoint, OecCmds.GetState, () => Array.Empty<byte>(), Timeout);
}
