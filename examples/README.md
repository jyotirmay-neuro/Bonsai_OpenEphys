# Example workflows

Ready-to-run Bonsai workflows for the **Bonsai.OEconnect** package and the **BonLink** Open Ephys
plugin. Each workflow carries a note (the **#** node) that explains it. Double-click a node while
the workflow runs to open its visualizer.

Before you start:

1. Install both parts ([installation](../docs/install.md)).
2. In Open Ephys, build a signal chain with **BonLink** before the **Record Node**, then press ▶
   (acquisition must be running). A chain that works for every example:

   ```text
   File Reader (or Acquisition Board) → Spike Detector → BonLink → Record Node
   ```

   ![Example Open Ephys signal chain](../docs/images/signal-chain.png)

3. Open a `.bonsai` file in the Bonsai editor and press **Start**.

All examples leave **Endpoint** empty, which means "the one BonLink node on this computer". With
several BonLink nodes, set Endpoint to `node:<id>`; the id is in the node's title bar. Files are
written to a `logs` folder next to the workflow, and every file name ends with the start time
(for example `run_log_2026-12-15T13_26_11.csv`).

Settings of every node: [Bonsai node reference](../docs/bonsai-nodes.md).
Settings of BonLink: [BonLink plugin reference](../docs/bonlink-plugin.md).

| Workflow | What it shows |
|---|---|
| [01 Connection check](#01-connection-check) | Is Bonsai talking to Open Ephys? |
| [02 View the raw signal](#02-view-the-raw-signal) | Live signal in µV |
| [03 View a filtered signal](#03-view-a-filtered-signal) | Signal after an Open Ephys filter |
| [04 View spikes and TTL inputs](#04-view-spikes-and-ttl-inputs) | Spike and digital-input events, saved to CSV |
| [05 TTL output test](#05-ttl-output-test) | Bonsai sends TTL pulses |
| [06 Recording control test](#06-recording-control-test) | Bonsai starts and stops recording |
| [10 Stimulus + heartbeat, recording from Bonsai](#10-stimulus--heartbeat-recording-controlled-from-bonsai) | A complete experiment run with a run log |
| [11 Closed loop: spike-triggered stimulation](#11-closed-loop-spike-triggered-stimulation) | Spike → pulse |
| [12 Closed loop: signal-threshold stimulation](#12-closed-loop-signal-threshold-stimulation) | Threshold crossing → pulse |

---

## 01 Connection check

[01_connection_check.bonsai](01_connection_check.bonsai)

![01](images/01_connection_check.png)

Start acquisition in Open Ephys, then press Start in Bonsai.

- **OpenEphysSession**: `connected via SharedMem, acquiring, N messages, 0 dropped`. N should
  keep rising and dropped should stay 0.
- **ChannelMetadata**: one line per stream, for example `source 0: 16 channels at 40000 Hz`.
- **SyncPoints**: one per second while acquiring.

If nothing appears, see [common problems](../docs/bonlink-plugin.md#common-problems).

## 02 View the raw signal

[02_view_raw_signal.bonsai](02_view_raw_signal.bonsai)

![02](images/02_view_raw_signal.png)

`RawSamples → ToMicrovolts → ToMat`. Double-click **ToMat** to see the waveforms (one row per
channel). To pick one stream of a multi-stream source (for example Neuropixels AP), set
**SourceId** on RawSamples; `-1` receives all streams.

## 03 View a filtered signal

[03_view_filtered_signal.bonsai](03_view_filtered_signal.bonsai)

![03](images/03_view_filtered_signal.png)

Open Ephys chain: `Source → Bandpass Filter → BonLink`, with BonLink's **Stream label** set to
**Filtered**. BonLink does not filter; it forwards what arrives. If FilteredSamples shows
nothing, the Stream label is still Raw. To view raw and filtered at the same time, branch the
chain into two BonLink nodes and set each Bonsai source's Endpoint to `node:<id>`.

## 04 View spikes and TTL inputs

[04_view_spikes_and_ttl.bonsai](04_view_spikes_and_ttl.bonsai)

![04](images/04_view_spikes_and_ttl.png)

- **Spikes** needs a Spike Detector with at least one electrode before BonLink.
- **TtlEvents** shows digital-input edges arriving at BonLink (for example acquisition-board
  inputs). Pulses sent by Bonsai itself do not come back here.
- Both are saved to `logs/spikes_<time>.csv` (SampleIndex, ElectrodeId, UnitId, Threshold) and
  `logs/ttl_inputs_<time>.csv` (SampleIndex, Line, Edge).

## 05 TTL output test

[05_ttl_output_test.bonsai](05_ttl_output_test.bonsai)

![05](images/05_ttl_output_test.png)

A 100 ms pulse on TTL line 0 once per second. The pulses are Open Ephys events: a Record Node
after BonLink saves them, and the LFP Viewer can overlay them. For a real electrical pulse, add
an output plugin after BonLink (Acq Board Output, Arduino Output, Pulse Pal) or turn on
**Board trigger** in BonLink.

## 06 Recording control test

[06_recording_control_test.bonsai](06_recording_control_test.bonsai)

![06](images/06_recording_control_test.png)

Press Start and Open Ephys starts recording into a new folder named `bonsai_test_<date>`. Press
Stop and the recording stops. **RecordingStates** shows each change. Acquisition must already
be running.

## 10 Stimulus + heartbeat, recording controlled from Bonsai

[10_stimulus_heartbeat_recording.bonsai](10_stimulus_heartbeat_recording.bonsai)

![10](images/10_stimulus_heartbeat_recording.png)

A complete experiment run. Open Ephys acquires all the time; Bonsai decides when to record.

1. In Open Ephys: `Source → (Spike Detector) → BonLink → Record Node`. Press ▶.
2. In Bonsai press **Start**. **RecordWhileRunning** starts recording in Open Ephys (new folder
   `stim_heartbeat_<date>`) and waits until Open Ephys confirms.
3. Once recording is confirmed (the **Recording** subject), two timers start:
   - **stimulus**: a 1 s pulse on TTL line 0 every 10 s (0.1 Hz), the first one 5 s in
     (top Timer → SubscribeWhen → PulseTtl → MarkEvent);
   - **heartbeat**: a 50 ms pulse on TTL line 1 every 0.5 s (2 Hz)
     (second Timer → … → MarkEvent).
4. Press **Stop** in Bonsai: the timers stop, and RecordWhileRunning stops the recording.

What is saved:

| File | Content |
|---|---|
| `logs/run_log_<time>.csv` | One row per event: `Label` (recording_started, stimulus, heartbeat), `Count`, `HostTime`, `SampleIndex` (Open Ephys sample number when Bonsai logged it), `SampleRateHz`, `Value` |
| `logs/spikes_<time>.csv` | Every spike Bonsai received |
| `logs/raw_<time>.bin` | The streamed signal as Bonsai received it: int16, all channels of one sample after another (same layout as Open Ephys' `continuous.dat`) |
| Open Ephys folder `stim_heartbeat_<date>/` | The full recording: continuous data, spikes, and the pulses in `events/BonLink-<id>.<stream>/TTL/` (`states`: +1/-1 = line 0 high/low = stimulus, +2/-2 = line 1 = heartbeat) |

Visualizers: double-click the top **ToMat** for the signal in µV, **Spikes** for spikes, and
the **MarkEvent** nodes to see events as they happen.

Lining up the log with the recording: the n-th `stimulus` row in the run log is the n-th `+1`
edge in Open Ephys' TTL `states`. The exact pulse sample is in Open Ephys' `sample_numbers`.
The log's `SampleIndex` is the sample Bonsai had seen when it sent the command, usually 1-30 ms
earlier.

Change the rates in the two **Timer** nodes (`Period`), the pulse lines and widths in
**PulseTtl**, and the folder name in RecordWhileRunning's **Prefix**.

## 11 Closed loop: spike-triggered stimulation

[11_closed_loop_spike_triggered.bonsai](11_closed_loop_spike_triggered.bonsai)

![11](images/11_closed_loop_spike_triggered.png)

Every spike on electrode 0 (the first electrode in the Spike Detector) sends a 5 ms pulse on TTL
line 2, at most one pulse per 0.5 s.

- Electrode: double-click **Condition** to open it, select the **Equal** node and set its `Value` to the electrode number (counted from 0).
- Refractory time: **GateInterval** `Interval`.
- Line and width: **PulseTtl**.
- `logs/closed_loop_log_<time>.csv` lists every trigger.

Open Ephys chain: `Source → Bandpass Filter → Spike Detector → BonLink → Record Node`, plus an
output plugin for a physical pulse.

## 12 Closed loop: signal-threshold stimulation

[12_closed_loop_threshold.bonsai](12_closed_loop_threshold.bonsai)

![12](images/12_closed_loop_threshold.png)

Watches channel 0. When the signal goes beyond ±100 µV, a 10 ms pulse goes out on TTL line 3, at
most one per second.

`RawSamples → ToMicrovolts → ToMat → SelectChannels → Abs → ConvertScale → Threshold →
CountNonZero → Condition (> 0) → GateInterval → PulseTtl → MarkEvent → CsvWriter`

- Channel: **SelectChannels** `Channels`.
- Level in µV: **Threshold** `ThresholdValue`.
- **ConvertScale** turns the samples into 32-bit numbers, which Threshold needs.
- `logs/threshold_log_<time>.csv` lists every trigger.

For a band-limited trigger (for example spindles or ripples), put a Bandpass Filter before BonLink
in Open Ephys and use FilteredSamples instead of RawSamples.

---

## Regenerating the examples

The `.bonsai` files and the images are generated, so they always load in Bonsai without losing
settings. See [tools/examples](../tools/examples/README.md).
