# Configure and use OEconnect

After [installation](install.md), place BonLink in the Open Ephys signal chain
and build a Bonsai workflow for the data or commands you need.

## Display continuous signals

For signals directly from your source:

```text
Open Ephys:  Source → BonLink
Bonsai:      RawSamples → ToMat
```

Start acquisition in Open Ephys, then run the Bonsai workflow. Open the `ToMat`
visualizer to view a matrix with channels as rows and samples as columns.

To display calibrated values, use `RawSamples → ToMicrovolts → ToMat`.
`ToPhysicalUnits` converts to the source's advertised units instead. Both
conversions wait for channel metadata, so the first converted block may arrive
later than the first unscaled block.

BonLink forwards the signal at its position in the chain. To receive filtered
signals, put a filter upstream, set **Stream label** to `Filtered`, and use
`FilteredSamples` in Bonsai. To receive both raw and filtered signals, use two
BonLink nodes on separate branches and give each Bonsai source an explicit
`Endpoint`.

## Select channels and streams

Set **Channels** in the plugin before starting acquisition. Use zero-based
indices such as `0-15` or `2,5,8-12`; leave it empty or use `*` for all channels.
Selection applies within each Open Ephys DataStream. Requested order is
preserved, duplicates are removed, and indices absent from a stream are omitted.

Use `ChannelMetadata` in Bonsai to inspect channel names, original indices,
units, calibration and sample rates. `RawSamples` and `FilteredSamples` have a
`SourceId` property: `-1` receives all streams; another value selects one stream
from that session's metadata. **SourceId identifies a DataStream within a
session**, rather than an Open Ephys processor or node.

## Choose a session

Leave `Endpoint` empty when you have one local BonLink node. Bonsai selects
the newest live session. Operators using the same endpoint share a connection.

With several BonLink nodes, set `Endpoint` to `node:<id>` on every source and
command operator that should use a particular node. `<id>` is the number in the
node's title bar in Open Ephys (for example `node:101`). BonLink's **Advanced...**
panel shows the exact value to type.

A full shared-memory address also works: BonLink's Advanced panel shows it as
`shm://...`. It changes each time Open Ephys starts, so prefer `node:<id>`.

For a TCP session, specify both sockets:

```text
tcp://<oe-host>:5557|tcp://<oe-host>:5558
```

## Control acquisition and recording

Connect a trigger, such as a Bonsai `Timer`, to a command operator:

| Operator | Action and properties |
|---|---|
| `RecordWhileRunning` | Record for exactly as long as the workflow runs (a source; needs no trigger). `Directory` and `Prefix` as below. |
| `StartAcquisition` / `StopAcquisition` | Start or stop the Open Ephys acquisition session. |
| `StartRecording` | Start recording; use `Directory` and `Prefix` to choose the output location and name. |
| `StopRecording` | Stop recording. |
| `GetState` | Request an updated session-state snapshot. |
| `SetTtl` | Set event `Line` to `Edge = 1` (high) or `0` (low). |
| `PulseTtl` | Pulse event `Line` for `WidthMicroseconds` (default 1000). |

Each input sends a command. The operator passes that input downstream after the
command's terminal acknowledgement. `Timeout` defaults to 10 seconds. If a
command times out or a workflow is cancelled, a command already posted to Open
Ephys may still execute. Check session state before retrying.

Observe `RecordingStates` for recording mode and Record Node directories.
Recording acknowledgements and `IsRecording` reflect the GUI's requested mode;
Open Ephys opens recording files asynchronously. Confirm that samples are being
recorded before relying on the first TTL marker. Keep a Record Node downstream
of BonLink to record its output events.

## Receive spikes and digital events

Use `Spikes` with a Spike Detector or sorter upstream of BonLink. Adjust your
workflow's electrode and unit filters to match the detector's output.

Use `TtlEvents` for board digital inputs or events generated upstream of
BonLink. TTL commands issued by this BonLink node travel downstream and do
not appear again in its own `TtlEvents` stream.

## Drive a physical TTL output

Route BonLink events into a compatible Open Ephys output plugin:

```text
Source → BonLink → Output plugin
                  → Record Node
```

Configure the output plugin's input channel and physical line mapping. Suitable
options depend on your equipment and can include Acquisition Board Output,
Arduino Output or Pulse Pal. `Line` in Bonsai is zero-based; check how the output
plugin labels its physical connectors.

**Direct board trigger** is an optional pulse-only route for acquisition plugins
that accept `ACQBOARD TRIGGER` messages. It is off by default, needs active
acquisition, and does not provide a general latched `SetTtl` output. Check your
source plugin's capabilities before enabling it.

Pulse event timing is scheduled in sample units; physical timing also depends
on the output plugin and hardware. Use the [latency measurement guide](perf/closed_loop_latency.md)
when timing matters to your experiment.

## Plugin settings

Stop acquisition before changing settings marked **Yes** in the last column.

| Setting | Purpose | Stop acquisition? |
|---|---|---|
| Transport | `Auto` and `SharedMem` try shared memory, then fall back to ZeroMQ if it cannot be created. `Zmq` selects TCP. | Yes |
| Stream continuous | Publish continuous samples; enabled by default. | No |
| Stream label | Send incoming samples to `RawSamples` or `FilteredSamples`. | Yes |
| Stream spikes | Forward upstream spike events; enabled by default. | No |
| Stream TTL events | Forward upstream digital edges; enabled by default. | No |
| Channels | Choose channel indices within each DataStream. | Yes |
| Ring slot size | Frame capacity; default 64 KiB. Large continuous blocks split along time while retaining all selected channels. | Yes |
| Ring slot count | Shared-memory buffering depth; default 256. More slots use more memory and absorb longer consumer stalls. | Yes |
| Wakeup batch | Notify shared-memory readers every 1–256 continuous frames; default 1. Larger batches can add delay. | Yes |
| ZMQ bind address | Local interface for TCP; default `127.0.0.1`. Also used if shared memory falls back to TCP. | Yes |
| ZMQ data / command ports | Default `5557` and `5558`; choose different ports and match both in Bonsai. | Yes |
| Direct board trigger | Enable supported acquisition-board pulse messages. | No |

One sample across all selected channels must fit the frame capacity. Wakeup
batch 1 is appropriate for timing-sensitive workflows; events and command
acknowledgements notify readers immediately.

The plugin's status line shows the active transport, board and rejected-frame
count. A full buffer rejects incoming frames. Bonsai's `DropCount` reports
detected gaps and can differ from the plugin's rejected-frame total. For TCP,
these counters are not a complete count of packets lost by the network.

## Connect over a network

Use ZeroMQ when Open Ephys and your Bonsai host run on different computers.
Loopback (`127.0.0.1`) is local and requires no keys. Any other bind address
requires CURVE authentication for both data and commands.

Create separate server and client CURVE key pairs with a ZeroMQ-compatible key
generator. Each key must be a **40-character Z85 string**. Keep secret keys
private and copy only the public keys between computers.

For example, with Python and [PyZMQ](https://pyzmq.readthedocs.io/en/latest/howto/curve.html)
installed, run this once for the server and once for the client:

```sh
python -m pip install pyzmq
python -c "import zmq; public, secret = zmq.curve_keypair(); print('Public:', public.decode('ascii')); print('Secret:', secret.decode('ascii'))"
```

Python is only needed for this key-generation option, not for running OEconnect.

On the Open Ephys computer, set these environment variables in a shell **before
launching the GUI from that shell**:

```powershell
$env:OEC_ZMQ_CURVE_SECRET = '<server secret key>'
$env:OEC_ZMQ_AUTHORIZED_CLIENT = '<client public key>'
```

Set **Transport** to `Zmq`, choose the desired bind interface, and allow the
chosen data and command ports through the firewall for the client computer.

On the Bonsai computer, set the following before launching Bonsai from that shell:

```powershell
$env:OEC_ZMQ_CURVE_SERVER_PUBLIC = '<server public key>'
$env:OEC_ZMQ_CURVE_SECRET = '<client secret key>'
```

Set `Endpoint` to `tcp://<oe-host>:5557|tcp://<oe-host>:5558`, substituting your
host and configured ports. Applications opened from the Start menu will not
inherit temporary environment variables set in a different shell. The server
allows the configured client public key; use that identity for this connection.

## Bonsai operator reference

| Group | Operators |
|---|---|
| Samples and events | `RawSamples`, `FilteredSamples`, `Spikes`, `TtlEvents` |
| Session and timing | `OpenEphysSession`, `SyncPoints`, `StreamClocks`, `SampleToHostTime` |
| Metadata and state | `ChannelMetadata`, `RecordingStates` |
| Conversion | `ToMat`, `ToPhysicalUnits`, `ToMicrovolts` |
| Commands | `StartAcquisition`, `StopAcquisition`, `StartRecording`, `StopRecording`, `GetState`, `SetTtl`, `PulseTtl` |

`SampleToHostTime` uses a fit specific to the source and acquisition epoch.
It returns `DateTime.MinValue` until a usable clock fit exists. A sample index
from one stream should not be interpreted using another stream's sample rate.

## Troubleshooting

| Symptom | What to do |
|---|---|
| No samples | Check acquisition, Stream continuous, Stream label and Endpoint. |
| Raw and filtered sources receive the wrong signal | Check each node's position in the chain and give the two nodes separate endpoints. |
| No spikes | Add or configure an upstream detector; check electrode and unit filters. |
| No physical TTL | Confirm acquisition and the output plugin's routing. Verify the event in Open Ephys before checking the physical line. |
| First marker is missing from a recording | Confirm the Record Node has begun recording samples before sending the marker. |
| DropCount increases | Reduce visualization or processing load, select fewer channels, or increase ring depth for brief stalls. Sustained overload requires reducing the work or data rate. |
| Network session fails | Check both ports, firewall rules, key pairs and environment inheritance. |
| A previously connected source raises an error | Check that Open Ephys is still running; stop the workflow, restore the session, and restart it. |
