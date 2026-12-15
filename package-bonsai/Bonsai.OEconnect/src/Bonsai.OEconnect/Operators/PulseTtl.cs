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
    "Sends one TTL pulse (line high, then low after WidthMicroseconds) each time an input " +
    "arrives, and passes the input on once Open Ephys confirms. Timing is exact to the " +
    "sample. Both edges are Open Ephys events, saved by any Record Node after BonLink. " +
    "For a real electrical pulse add an output plugin after BonLink (Acq Board Output, " +
    "Arduino Output, Pulse Pal) or turn on \"Board trigger\" in BonLink.")]
[WorkflowElementCategory(ElementCategory.Sink)]
public class PulseTtl
{
    [Category("Connection"), Description(CommonText.Endpoint)]
    public string Endpoint { get; set; } = string.Empty;

    [Category("Pulse"), Description("TTL line number, starting at 0 (the acquisition board has lines 0-7).")]
    public byte Line { get; set; }

    [Category("Pulse")]
    [Description(
        "How long the line stays high, in microseconds (1000 = 1 ms, 1000000 = 1 s). " +
        "Rounded to whole samples; at least one sample.")]
    public uint WidthMicroseconds { get; set; } = 1000;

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
        CommandOperator.Send(source, Endpoint, OecCmds.PulseTtl,
                             () => CmdSender.PulseArguments(Line, true, WidthMicroseconds), Timeout);
}
