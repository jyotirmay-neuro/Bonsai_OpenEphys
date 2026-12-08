# Bonsai.OEconnect

NuGet package providing Bonsai-rx operators for OpenEphys streaming and control.

Talks to the OEconnect OE GUI plugin over shared memory on the same machine
or ZeroMQ across machines. Physical latency depends on acquisition and GUI
buffering. Builds target .NET Framework 4.7.2, .NET 8 and .NET 10 LTS. See
[`docs/configuration.md`](https://github.com/jyotirmay-neuro/Bonsai_OpenEphys/blob/main/docs/configuration.md) for options and
[`docs/status.md`](https://github.com/jyotirmay-neuro/Bonsai_OpenEphys/blob/main/docs/status.md) for what is functional.

## Build

The package embeds the native `oeconnect.dll`, so build `libshared` first —
`Bonsai.OEconnect.csproj` picks it up from
`libshared/oeconnect/build/Release/oeconnect.dll`.

```powershell
cmake -S ../../libshared/oeconnect -B ../../libshared/oeconnect/build
cmake --build ../../libshared/oeconnect/build --config Release

dotnet build src/Bonsai.OEconnect/Bonsai.OEconnect.csproj -c Release
dotnet test --project tests/Bonsai.OEconnect.Tests/Bonsai.OEconnect.Tests.csproj -c Release -f net10.0
dotnet pack  src/Bonsai.OEconnect/Bonsai.OEconnect.csproj -c Release -o ../../dist/nupkg
```

Targets net472, net8.0 and net10.0. .NET 8 is a legacy host compatibility
target; .NET 10 is LTS. The net10 binaries are also tested on .NET 11.

> `PackageTags` **must** contain `Bonsai` with a capital B. Bonsai matches that
> tag case-sensitively to decide whether to register the assembly in
> `Bonsai.config`. With a lowercase tag the package installs and the DLL
> resolves, but **no operators appear in the toolbox**.

## Install

See [`docs/install.md`](https://github.com/jyotirmay-neuro/Bonsai_OpenEphys/blob/main/docs/install.md). Briefly: add `dist/nupkg` as a
package source in **Tools ▸ Manage Packages**, install `Bonsai.OEconnect`,
restart Bonsai.

## Operators

All operators expose an `Endpoint` property. Leave it **empty** for
auto-discovery of the running OE session; all nodes sharing an endpoint share a
single connection.

| Category | Operator | Purpose | Status |
|---|---|---|---|
| Source | `RawSamples` | Continuous broadband blocks | **Working** |
| Source | `FilteredSamples` | The `FILTERED_BLOCK` stream | **Working** — from an OEconnect node whose *Stream label* is `Filtered` |
| Source | `SyncPoints` | 1 Hz sample-index ↔ host-clock pairs | **Working** |
| Source | `OpenEphysSession` | 1 Hz liveness / frame / drop counts | **Working** |
| Source | `Spikes` | Spike events | **Working** — needs an upstream Spike Detector in the OE chain |
| Source | `TtlEvents` | TTL edges | **Working** — board digital inputs + upstream event generators |
| Source | `ChannelMetadata` | Channel names, indices, units and bitVolts | **Working** |
| Source | `RecordingStates` | GUI mode, Record Node paths and numbers | **Working** |
| Source | `StreamClocks` | Independent clock/UTC observations | **Working** |
| Transform | `ToPhysicalUnits` / `ToMicrovolts` | Calibrated double samples | **Working** — waits for metadata |
| Transform | `ToMat` | `RawBlock` → OpenCV `Mat` (rows = channels) | **Working** |
| Transform | `SampleToHostTime` | Drift-corrected `DateTimeOffset` per block | **Working** |
| Sink | `StartRecording` | Start every OE Record Node | **Working** |
| Sink | `StopRecording` | Stop recording; acquisition continues | **Working** |
| Sink | `StartAcquisition` / `StopAcquisition` | Acquisition with terminal ACKs | **Working**, including idle restart |
| Sink | `GetState` | Request a RecordingStates snapshot | **Working** |
| Sink | `SetTtl` | Latch a TTL line high/low | **Working** — needs a downstream output plugin |
| Sink | `PulseTtl` | Pulse a line, auto-clear after a width | **Working** — output plugin, or *Direct board trigger* |

## Seeing your data

`RawSamples` emits a `RawBlock`, which Bonsai will not plot directly. Convert it:

```
RawSamples  →  ToMat  →  (right-click ToMat → Visualizer)
```

`ToMat` yields an OpenCV `Mat` with **rows = channels, cols = samples**, which the
Bonsai.Dsp matrix/waveform visualizers render as live traces.

**Units:** RawBlock samples are int16 ADC counts. Use
`RawSamples → ToMicrovolts → ToMat` for calibrated traces, or ToPhysicalUnits for
the source's advertised units. Scaling omits blocks arriving before complete
metadata. Each block exposes its channel metadata.

**Buffer lifetime:** session-decoded blocks own their storage and remain valid
after OnNext. Clone makes a separate copy; ToMat also copies.

## Health check

Add an `OpenEphysSession` node and watch:

- `IsConnected` — true
- `FrameCount` — rising steadily (≈940 /s at 30 kHz with 32-sample blocks)
- `DropCount` — zero

`FrameCount` stuck at 0 means the plugin is not publishing: confirm OE
acquisition is running and **Stream continuous** is enabled in the plugin editor.

> `DropCount` counts frames carrying `BIT_LOST_DATA`, i.e. the number of **gaps**,
> not the number of frames lost — the OE editor's status line has that total.
> Large callbacks split along time while retaining selected channels. One sample
> across all selected channels must still fit in a slot.

Command sinks await terminal ACKs and propagate errors. Recording mode confirms
the GUI request; its writer may still be opening files. See
[recording semantics](https://github.com/jyotirmay-neuro/Bonsai_OpenEphys/blob/main/docs/status.md). Timeout cannot undo a posted command.

See the [examples](https://github.com/jyotirmay-neuro/Bonsai_OpenEphys/tree/main/examples) for workflows.
