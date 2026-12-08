using System;
using System.ComponentModel;
using System.Reactive.Linq;
using Bonsai;
using Bonsai.OEconnect.Sessions;
using Bonsai.OEconnect.Interop;

namespace Bonsai.OEconnect.Operators;

[Combinator]
[Description(
    "Latches a TTL output line high or low on the acquisition board, via the " +
    "OEconnect plugin (Bonsai never talks to board firmware directly). The line " +
    "stays in that state until you change it - use PulseTtl for a timed pulse. " +
    "Fire-and-forget: the command is queued and applied at the plugin's next " +
    "acquisition callback (~1 ms at 30 kHz), and this node does not wait for the " +
    "acknowledgement. The plugin publishes the edge on OpenEphys' event bus, so it " +
    "is captured by any Record Node. To drive a PHYSICAL line, place an output " +
    "plugin (Acq Board Output, Arduino Output, Pulse Pal) downstream of OEconnect " +
    "in the OE signal chain and point it at this line.")]
[WorkflowElementCategory(ElementCategory.Sink)]
public class SetTtl
{
    [Description(
        "Which OE session to command. Empty = auto-discovery (newest live " +
        "plugin). Otherwise \"shm://...\" or \"tcp://host:5557|tcp://host:5558\".")]
    public string Endpoint { get; set; } = string.Empty;

    [Description("Zero-based TTL output line on the board (Rhythm FPGA exposes 8).")]
    public byte Line { get; set; }

    [Description("Level to drive: 1 = high (rising edge), 0 = low (falling edge).")]
    public byte Edge { get; set; }

    [Description("Maximum time to wait for the command to complete.")]
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);

    public IObservable<TSource> Process<TSource>(IObservable<TSource> source) =>
        CommandOperator.Send(source, Endpoint, OecCmds.SetTtl,
                             () => new byte[] { Line, Edge }, Timeout);
}
