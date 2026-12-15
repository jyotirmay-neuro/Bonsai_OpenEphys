using System;
using System.Xml;
using System.Xml.Serialization;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using System.Threading;
using System.Threading.Tasks;
using Bonsai;
using Bonsai.OEconnect.Data;
using Bonsai.OEconnect.Interop;
using Bonsai.OEconnect.Sessions;

namespace Bonsai.OEconnect.Operators;

[Combinator]
[Description(
    "Records in Open Ephys for exactly as long as this workflow runs: starts recording " +
    "when you press Start in Bonsai and stops it when you press Stop. Emits the " +
    "recording state (folder, recording number of every Record Node) once Open Ephys " +
    "confirms that it is recording. Acquisition must already be running in Open Ephys.")]
[WorkflowElementCategory(ElementCategory.Source)]
public class RecordWhileRunning
{
    [Category("Connection")]
    [Description(CommonText.Endpoint)]
    public string Endpoint { get; set; } = string.Empty;

    [Category("Recording")]
    [Description("Folder on the Open Ephys computer that recordings go into. Empty keeps the folder set in Open Ephys.")]
    public string Directory { get; set; } = string.Empty;

    [Category("Recording")]
    [Description("Text put in front of the recording folder name (Open Ephys \"prepend\" text). Empty keeps the Open Ephys setting.")]
    public string Prefix { get; set; } = string.Empty;

    [Category("Connection")]
    [Description(CommonText.Timeout)]
    [XmlIgnore]
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>XML form of <see cref="Timeout"/>; TimeSpan itself does not serialize.</summary>
    [Browsable(false), XmlElement(nameof(Timeout))]
    public string TimeoutXml
    {
        get => XmlConvert.ToString(Timeout);
        set => Timeout = XmlConvert.ToTimeSpan(value);
    }

    public IObservable<RecordingState> Process() => Observable.Create<RecordingState>(observer =>
    {
        string endpoint = Endpoint, directory = Directory, prefix = Prefix;
        TimeSpan timeout = Timeout;
        Session session;
        try { session = SessionRegistry.Acquire(endpoint); }
        catch (Exception error) { observer.OnError(error); return Disposable.Empty; }

        var cancellation = new CancellationTokenSource();
        var start = Task.Run(async () =>
        {
            try
            {
                var before = session.Recording;
                await session.SendCommandAsync(OecCmds.StartRecord,
                    CmdSender.StartRecordArguments(directory, prefix), timeout, cancellation.Token).ConfigureAwait(false);
                // Ask for a fresh snapshot and wait for one that shows the recording.
                var confirmed = session.RecordingSubject
                    .Where(state => !ReferenceEquals(state, before) && state.IsRecording)
                    .FirstAsync()
                    .Timeout(timeout)
                    .ToTask(cancellation.Token);
                await session.SendCommandAsync(OecCmds.GetState, Array.Empty<byte>(), timeout,
                                               cancellation.Token).ConfigureAwait(false);
                observer.OnNext(await confirmed.ConfigureAwait(false));
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception error) { observer.OnError(error); }
        });

        return Disposable.Create(() =>
        {
            cancellation.Cancel();
            try
            {
                // Sent even if the start is still in flight: stopping a GUI that is
                // not recording is harmless, leaving one recording is not.
                session.SendCommandAsync(OecCmds.StopRecord, Array.Empty<byte>(), timeout)
                       .Wait(timeout + TimeSpan.FromSeconds(1));
            }
            catch (Exception error)
            {
                Trace.WriteLine("[Bonsai.OEconnect] RecordWhileRunning could not stop recording: " + error.Message);
            }
            finally
            {
                SessionRegistry.Release(endpoint, session);
                cancellation.Dispose();
            }
        });
    });
}

[Combinator]
[Description(
    "Turns each input into an experiment-log row: a label, a running count, the " +
    "Bonsai host time and the Open Ephys sample number at that moment. Connect it to " +
    "CsvWriter to save a run log you can line up with the Open Ephys recording.")]
[WorkflowElementCategory(ElementCategory.Transform)]
public class MarkEvent
{
    [Category("Event")]
    [Description("Name written in the Label column, e.g. stimulus, heartbeat, trial_start.")]
    public string Label { get; set; } = "event";

    [Category("Connection")]
    [Description(CommonText.Endpoint)]
    public string Endpoint { get; set; } = string.Empty;

    [Category("Connection")]
    [Description("Which Open Ephys stream's sample clock to read (0 = first stream). " +
                 "Needs \"Send continuous\" on in BonLink; otherwise SampleIndex is -1.")]
    public byte SourceId { get; set; }

    public IObservable<ExperimentEvent> Process<TSource>(IObservable<TSource> source) => Observable.Defer(() =>
    {
        string endpoint = Endpoint, label = Label;
        byte sourceId = SourceId;
        var session = SessionRegistry.Acquire(endpoint);
        long count = 0;
        return source.Select(value => new ExperimentEvent
        {
            Label = label,
            Count = Interlocked.Increment(ref count),
            HostTime = DateTimeOffset.Now,
            SampleIndex = session.NextSampleIndex(sourceId),
            SampleRateHz = session.SampleRate(sourceId),
            Value = Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""
        }).Finally(() => SessionRegistry.Release(endpoint, session));
    });
}

/// <summary>Property help shared by every node, so all nodes explain it the same way.</summary>
internal static class CommonText
{
    internal const string Endpoint =
        "Which BonLink node to talk to. Leave EMPTY when Open Ephys has one BonLink " +
        "node on this computer. With several nodes use node:<id>, where <id> is the " +
        "number in the node's title bar (e.g. node:101). For Bonsai on another " +
        "computer use tcp://<host>:5557|tcp://<host>:5558 (BonLink transport Zmq).";

    internal const string Timeout =
        "How long to wait for Open Ephys to confirm the command before reporting an error.";

    internal const string SourceId =
        "Which Open Ephys data stream to receive: -1 = all streams, 0 = first, 1 = second... " +
        "Only matters for sources with several streams (e.g. Neuropixels AP + LFP).";
}
