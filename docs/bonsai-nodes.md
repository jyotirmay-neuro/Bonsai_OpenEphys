# Bonsai node reference (Bonsai.OEconnect)

This page lists every node in the **Bonsai.OEconnect** package, what it does, what it outputs and
what each of its settings means. In the Bonsai editor the nodes are in the toolbox under
**OEconnect**. The same descriptions appear at the bottom of the property grid when you click a
node or a setting.

All nodes talk to a **BonLink** node in the Open Ephys signal chain. See
[BonLink plugin reference](bonlink-plugin.md) for the Open Ephys side.

- [Settings that many nodes share](#settings-that-many-nodes-share)
- [Data sources](#data-sources): RawSamples, FilteredSamples, Spikes, TtlEvents
- [Status and timing](#status-and-timing): OpenEphysSession, ChannelMetadata, RecordingStates, SyncPoints, StreamClocks
- [Conversion](#conversion): ToMicrovolts, ToPhysicalUnits, ToMat, SampleToHostTime
- [Control Open Ephys](#control-open-ephys): RecordWhileRunning, StartRecording, StopRecording, StartAcquisition, StopAcquisition, GetState
- [TTL output](#ttl-output): PulseTtl, SetTtl
- [Experiment log](#experiment-log): MarkEvent
- [What the outputs contain](#what-the-outputs-contain)

## Settings that many nodes share

| Setting | Default | Meaning |
|---|---|---|
| **Endpoint** | *(empty)* | Which BonLink node to talk to. **Leave it empty** when Open Ephys has one BonLink node on this computer. With several BonLink nodes, write `node:<id>`, where `<id>` is the number in that node's title bar in Open Ephys (for example `node:101`). For Bonsai on another computer, set BonLink's transport to Zmq and write `tcp://<host>:5557\|tcp://<host>:5558` (data port, then command port). |
| **Timeout** | 10 s | Command nodes only. How long to wait for Open Ephys to confirm a command. If no confirmation arrives in time, the workflow stops with an error. |
| **SourceId** | -1 | Data sources only. Which Open Ephys data stream to receive: `-1` = every stream, `0` = the first, `1` = the second, and so on. It matters only when the source has several streams (for example Neuropixels AP and LFP). |

Every node that uses the same Endpoint shares one connection, so you can add as many nodes as you
like without extra cost.

## Data sources

Sources start producing as soon as the workflow runs and Open Ephys is acquiring.

### RawSamples

Live continuous signal, as blocks of samples (all selected channels × a few milliseconds).
It receives what BonLink sends when its **Stream label** is **Raw**.

- Output: `RawBlock`: 16-bit ADC counts, plus the block's first sample number, the channel list
  and the stream.
- Settings: Endpoint, SourceId.
- Usually followed by **ToMicrovolts → ToMat**, then a visualizer or Bonsai.Dsp nodes.

### FilteredSamples

The same as RawSamples, but receives the BonLink node whose **Stream label** is **Filtered**.
BonLink does not filter anything itself. Put a filter (for example **Bandpass Filter**) before that
BonLink node in Open Ephys.

- Output: `RawBlock`. Settings: Endpoint, SourceId.
- If no data arrives, check that the BonLink node's Stream label really says Filtered.

### Spikes

One event per spike detected in Open Ephys: electrode, sorted unit, sample number and waveform.
It needs a **Spike Detector** (or a sorter) **before** BonLink in Open Ephys, and **Send spikes**
turned on in BonLink. BonLink forwards spikes; it does not detect them.

- Output: `SpikeEvent`. Settings: Endpoint.
- In the Spike Detector, electrodes are numbered from 1 in the Open Ephys window, but
  `ElectrodeId` counts from 0.

### TtlEvents

Digital (TTL) edges that Open Ephys sees before BonLink, for example the acquisition board's
digital inputs. It needs **Send TTL events** turned on in BonLink.

- Output: `TtlEvent` (line, rising or falling, sample number). Settings: Endpoint.
- Pulses that Bonsai itself sends (PulseTtl, SetTtl) are recorded by Open Ephys, but they do
  **not** come back through this node.

## Status and timing

### OpenEphysSession

Connection health, about once per second. It shows whether Bonsai is connected, the transport,
whether Open Ephys is acquiring or recording, how many messages arrived (`FrameCount`) and how many
were lost (`DropCount`), and the delay behind real time. Healthy means FrameCount keeps rising and
DropCount stays at 0. Its visualizer is the quickest connection check.

- Output: `SessionStatus`. Settings: Endpoint.

### ChannelMetadata

The channel list of every stream: names, units, ADC-to-volts factor and original channel numbers.
It emits again whenever the channel setup in Open Ephys changes.

- Output: `StreamDescriptor`. Settings: Endpoint.

### RecordingStates

The Open Ephys state, sent whenever it changes and after each GetState: acquiring or not,
recording or not, the parent recording folder, the prefix, and each Record Node's folder and
recording number.

- Output: `RecordingState`. Settings: Endpoint.
- Open Ephys counts recordings from 0. While the first recording is written the number is 0
  and the files go in a folder called `recording1`. The number goes up when recording stops.

### SyncPoints

About once per second: an Open Ephys sample number paired with the clock time on the Open Ephys
computer, plus every stream's channel count and sample rate. Use it to see that data is flowing,
or for custom clock alignment. SampleToHostTime already does the alignment for you.

- Output: `SyncPoint`. Settings: Endpoint.

### StreamClocks

Per-stream clock check points: a sample number, the matching time, the stream's sample rate, and
how well the clock model fits (residual, in µs). Use it for timing diagnostics.

- Output: `StreamClockPoint`. Settings: Endpoint.

## Conversion

### ToMicrovolts

Converts RawSamples or FilteredSamples blocks from ADC counts to microvolts (µV). It fails on
channels that are not voltages (for example accelerometer channels). To avoid that, choose only
voltage channels in BonLink's **Channels** field.

- Input `RawBlock`, output `ScaledBlock` (64-bit floating point, µV).
- Blocks that arrive before the channel list is known are skipped. This normally lasts under a
  second after connecting.

### ToPhysicalUnits

Like ToMicrovolts, but keeps each channel's own unit (µV, mV, V…). Use it when the stream mixes
units.

- Input `RawBlock`, output `ScaledBlock`.

### ToMat

Turns a block into a matrix (rows = channels, columns = samples) that Bonsai can plot and that
Bonsai.Dsp nodes can process. Attach a visualizer here to watch the signal live.

- Input `RawBlock` (gives a 16-bit matrix) or `ScaledBlock` (gives a 64-bit floating-point matrix).
- Some OpenCV-based Dsp nodes (for example Threshold) need 32-bit samples. In that case put a
  **ConvertScale** with Depth = F32 before them.

### SampleToHostTime

Pairs each RawSamples or FilteredSamples block with the wall-clock time (UTC) of its first sample,
corrected for drift between the acquisition hardware clock and the computer clock. For about the
first second it outputs `DateTimeOffset.MinValue`, until enough clock check points have arrived.

- Input `RawBlock`, output `(RawBlock block, DateTimeOffset time)`.
- Settings: Endpoint. Use the same value as the source node that feeds it.

## Control Open Ephys

Command nodes act once per input that reaches them. They pass the input on only after Open
Ephys confirms. If Open Ephys refuses or does not answer within **Timeout**, the workflow stops
with an error.

### RecordWhileRunning

Records in Open Ephys for exactly as long as the workflow runs. Pressing **Start** in Bonsai starts
recording, and **Stop** stops it. It outputs the recording state once Open Ephys confirms that it
is recording. Acquisition must already be running in Open Ephys (press ▶ there first).

| Setting | Default | Meaning |
|---|---|---|
| Endpoint | *(empty)* | See above. |
| Directory | *(empty)* | Folder on the Open Ephys computer for the recording. Empty keeps the folder set in Open Ephys. |
| Prefix | *(empty)* | Text put in front of the recording folder name (Open Ephys "prepend" text), for example `mouse12_`. Empty keeps the Open Ephys setting. When Directory or Prefix is set, Open Ephys starts a new folder. |
| Timeout | 10 s | See above. Also used when stopping. |

It is a source: it needs no input. Use it as the first node of a workflow and branch from it (for
example into a BehaviorSubject) to start other parts only once recording has begun.

### StartRecording / StopRecording

Press Record / stop recording in Open Ephys (all Record Nodes) each time an input arrives. Use
them when recording should follow events in the workflow (for example one recording per trial).
To record for exactly as long as the workflow runs, use RecordWhileRunning.

- StartRecording settings: Endpoint, Directory, Prefix, Timeout (as in RecordWhileRunning).
- StopRecording settings: Endpoint, Timeout. Acquisition keeps running.

### StartAcquisition / StopAcquisition

Press ▶ / ■ in Open Ephys each time an input arrives. Bonsai stays connected while acquisition is
stopped, so StartAcquisition can start it again.

- Settings: Endpoint, Timeout.

### GetState

Asks Open Ephys to report its state each time an input arrives. The answer comes out of a
**RecordingStates** node, not out of GetState.

- Settings: Endpoint, Timeout.

## TTL output

Bonsai's TTL commands become TTL events on BonLink's own event channel ("BonLink TTL"). They
are exact to the sample. Every Record Node after BonLink saves them. To get a real electrical
pulse, place an output plugin after BonLink in Open Ephys (Acq Board Output, Arduino Output,
Pulse Pal), or turn on **Board trigger** in BonLink.

### PulseTtl

Sends one pulse each time an input arrives: the line goes high, then low after the set width.

| Setting | Default | Meaning |
|---|---|---|
| Endpoint | *(empty)* | See above. |
| Line | 0 | TTL line number, starting at 0. The acquisition board has lines 0-7. |
| WidthMicroseconds | 1000 | How long the line stays high, in microseconds (1000 = 1 ms, 1 000 000 = 1 s). Rounded to whole samples, at least one sample. |
| Timeout | 10 s | See above. |

### SetTtl

Sets a line high or low each time an input arrives. The line stays there until changed again.

| Setting | Default | Meaning |
|---|---|---|
| Endpoint | *(empty)* | See above. |
| Line | 0 | TTL line number, starting at 0. |
| Edge | 0 | 1 = set the line high, 0 = set it low. |
| Timeout | 10 s | See above. |

## Experiment log

### MarkEvent

Turns each input into one row of an experiment log: a label, a running count, the Bonsai host time
and the Open Ephys sample number at that moment. Connect it to **CsvWriter** to save a run log
that lines up with the Open Ephys recording.

| Setting | Default | Meaning |
|---|---|---|
| Label | `event` | Name written in the Label column, for example `stimulus`, `heartbeat`, `trial_start`. |
| Endpoint | *(empty)* | See above. |
| SourceId | 0 | Which stream's sample clock to read (0 = first stream). |

Output columns (`ExperimentEvent`): `Label`, `Count` (1, 2, 3…), `HostTime` (local time with
offset), `SampleIndex` (the latest Open Ephys sample Bonsai had received), `SampleRateHz`, and
`Value` (the input as text).

`SampleIndex` is the sample Bonsai had seen when the event was logged. For a TTL pulse, the exact
sample of the pulse is in the Open Ephys recording: in the BonLink TTL event files, which are
usually 1-30 ms later. Use the log's `Count` to match the two.

## What the outputs contain

| Type | Fields |
|---|---|
| `RawBlock` | `SampleIndex` (first sample), `NumChannels`, `NumSamples`, `Samples` (channel-major int16), `Channels` (name, units, BitVolts, original index), `SourceId`, `HostQpcTicks` |
| `ScaledBlock` | the same layout with `Samples` as double, in µV or physical units |
| `SpikeEvent` | `SampleIndex`, `ElectrodeId`, `UnitId`, `Threshold`, `Waveform` |
| `TtlEvent` | `SampleIndex`, `Line`, `Edge` (1 rising, 0 falling), `BoardId` |
| `SessionStatus` | `IsConnected`, `Transport`, `IsAcquiring`, `IsRecording`, `FrameCount`, `DropCount`, `EstimatedLagMs`, `LastErrorCode`, `LastErrorMessage` |
| `RecordingState` | `IsAcquiring`, `IsRecording`, `ParentDirectory`, `Prefix`, `RecordNodes` (node id, recording number, folder) |
| `SyncPoint` | `SampleIndex`, `FpgaSampleRateHz`, `Streams` (per stream: source id, channel count, sample rate) |
| `ExperimentEvent` | `Label`, `Count`, `HostTime`, `SampleIndex`, `SampleRateHz`, `Value` |

The text visualizer shows each of these as one readable line, for example
`spike electrode 3 unit 0 at sample 162921` or
`recording; Record Node 103 writing recording1 under C:\Data`.
