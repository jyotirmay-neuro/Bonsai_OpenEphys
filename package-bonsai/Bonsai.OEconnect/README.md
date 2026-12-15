# Bonsai.OEconnect

Bonsai operators for live electrophysiology data and control through the
BonLink plugin for Open Ephys.

Receive continuous samples, spikes and digital events; convert signals to
calibrated units; and control acquisition, recording and TTL events from a
Bonsai workflow.

## Install

Download `Bonsai.OEconnect.0.1.0.nupkg` and the plugin for your operating system
from the [OEconnect release](https://github.com/jyotirmay-neuro/Bonsai_OpenEphys/releases/tag/v0.1.0).
The package is distributed on GitHub only.

1. Install the plugin variant matching Open Ephys GUI 1.1.0 (`api-v10`) or
   0.6.7 (`api-v8`).
2. In Bonsai's **Manage Packages → Settings**, add the folder containing the
   `.nupkg` as a local package source. Keep the usual dependency feeds enabled.
3. Install **Bonsai.OEconnect** and restart Bonsai.

Use a Windows x64 Bonsai desktop environment with Bonsai.Core and Bonsai.Dsp
2.9.3. The package also contains native libraries for Windows, Linux and macOS
on x64 and ARM64 for compatible hosts. ARM64 libraries do not include ARM64
OpenCV visualizers or a Bonsai editor.

[Full installation guide](https://github.com/jyotirmay-neuro/Bonsai_OpenEphys/blob/main/docs/install.md)
· [Platform requirements](https://github.com/jyotirmay-neuro/Bonsai_OpenEphys/blob/main/docs/status.md)

## First workflow

Place BonLink downstream of your source in Open Ephys and start acquisition.
In Bonsai, connect:

```text
RawSamples → ToMat
```

Run the workflow and open the `ToMat` visualizer. Leave `Endpoint` empty for
one local session. Use `RawSamples → ToMicrovolts → ToMat` for calibrated
microvolts. Matrix rows are channels and columns are samples.

## Operators

| Task | Operators |
|---|---|
| Receive signals and events | `RawSamples`, `FilteredSamples`, `Spikes`, `TtlEvents` |
| Inspect channels and recording state | `ChannelMetadata`, `RecordingStates` |
| Monitor connection and timing | `OpenEphysSession`, `SyncPoints`, `StreamClocks` |
| Convert data | `ToMat`, `ToPhysicalUnits`, `ToMicrovolts`, `SampleToHostTime` |
| Control acquisition | `StartAcquisition`, `StopAcquisition`, `GetState` |
| Control recording | `StartRecording`, `StopRecording` |
| Send digital events | `SetTtl`, `PulseTtl` |

For continuous sources, `SourceId = -1` receives all DataStreams. Select a
specific stream using its metadata identifier. Use explicit endpoints for
multiple BonLink nodes or a remote session.

Command operators pass their input downstream after completion is acknowledged.
Recording state reflects the GUI's requested mode; check that recording has
begun before relying on the first marker. Spikes need an upstream detector.
Physical TTL needs a compatible downstream output plugin.

[Node reference](https://github.com/jyotirmay-neuro/Bonsai_OpenEphys/blob/main/docs/bonsai-nodes.md)
· [Configuration and usage](https://github.com/jyotirmay-neuro/Bonsai_OpenEphys/blob/main/docs/configuration.md)
· [Example workflows](https://github.com/jyotirmay-neuro/Bonsai_OpenEphys/tree/main/examples)
· [Report a problem](https://github.com/jyotirmay-neuro/Bonsai_OpenEphys/issues)
