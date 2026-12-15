using System;

namespace Bonsai.OEconnect.Data;

public readonly struct SpikeEvent
{
    public ulong SampleIndex { get; init; }
    public ulong HostQpcTicks { get; init; }
    public ushort ElectrodeId { get; init; }
    public ushort UnitId { get; init; }
    public float Threshold { get; init; }
    public ReadOnlyMemory<short> Waveform { get; init; }

    /// <summary>One readable line: electrode, unit and sample.</summary>
    public override string ToString() =>
        $"spike electrode {ElectrodeId} unit {UnitId} at sample {SampleIndex}";
}
