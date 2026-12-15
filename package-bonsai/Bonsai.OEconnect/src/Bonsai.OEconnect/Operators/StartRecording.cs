using System;
using System.Xml;
using System.Xml.Serialization;
using System.ComponentModel;
using System.Reactive.Linq;
using Bonsai;
using Bonsai.OEconnect.Sessions;
using Bonsai.OEconnect.Interop;

namespace Bonsai.OEconnect.Operators;

[Combinator]
[Description(
    "Presses Record in Open Ephys each time an input arrives (all Record Nodes), then " +
    "passes the input on once Open Ephys confirms. Acquisition must be running. To record " +
    "for exactly as long as the workflow runs, use RecordWhileRunning instead.")]
[WorkflowElementCategory(ElementCategory.Sink)]
public class StartRecording
{
    [Category("Connection"), Description(CommonText.Endpoint)]
    public string Endpoint { get; set; } = string.Empty;

    [Category("Recording")]
    [Description("Folder on the Open Ephys computer that recordings go into. Empty keeps the folder set in Open Ephys.")]
    public string Directory { get; set; } = string.Empty;

    [Category("Recording")]
    [Description("Text put in front of the recording folder name (Open Ephys \"prepend\" text). Empty keeps the Open Ephys setting.")]
    public string Prefix { get; set; } = string.Empty;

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

    public IObservable<TSource> Process<TSource>(IObservable<TSource> source) =>
        CommandOperator.Send(source, Endpoint, OecCmds.StartRecord,
                             () => CmdSender.StartRecordArguments(Directory, Prefix), Timeout);
}
