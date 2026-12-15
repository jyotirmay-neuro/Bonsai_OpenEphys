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
    "Sets a TTL line high or low each time an input arrives; the line stays there until " +
    "changed (use PulseTtl for a timed pulse). The edge is an Open Ephys event, saved by " +
    "any Record Node after BonLink. For a real electrical signal add an output plugin " +
    "after BonLink (Acq Board Output, Arduino Output, Pulse Pal).")]
[WorkflowElementCategory(ElementCategory.Sink)]
public class SetTtl
{
    [Category("Connection"), Description(CommonText.Endpoint)]
    public string Endpoint { get; set; } = string.Empty;

    [Category("TTL"), Description("TTL line number, starting at 0 (the acquisition board has lines 0-7).")]
    public byte Line { get; set; }

    [Category("TTL"), Description("1 = set the line high, 0 = set it low.")]
    public byte Edge { get; set; }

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
        CommandOperator.Send(source, Endpoint, OecCmds.SetTtl,
                             () => new byte[] { Line, Edge }, Timeout);
}
