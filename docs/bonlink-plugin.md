# BonLink plugin reference (Open Ephys side)

**BonLink** is the Open Ephys plugin that connects the Open Ephys GUI to Bonsai. It sends the
data arriving at its place in the signal chain to Bonsai, and it carries out Bonsai's commands:
start and stop recording or acquisition, and TTL output. The Bonsai side is the
**Bonsai.OEconnect** package (see the [Bonsai node reference](bonsai-nodes.md)).

BonLink appears in the Open Ephys processor list under **Sinks**. Drag it into the signal chain
**after** everything whose output Bonsai should see. Put it **before** the Record Node, so the
recording also contains the TTL events Bonsai sends.

```
File Reader / Acquisition Board → (Bandpass Filter) → (Spike Detector) → BonLink → Record Node
```

> Older versions called this plugin **OEconnect**. A saved Open Ephys configuration that
> contains an "OEconnect" node will not load it any more: delete that node and add **BonLink**
> in the same place.

## The editor

![BonLink editor in Open Ephys 1.1](images/bonlink-editor.png)

| Control | Default | Meaning |
|---|---|---|
| **Transport** | Auto | How data reaches Bonsai. **Auto** uses shared memory and falls back to ZMQ if shared memory cannot be created. **SharedMem** works on the same computer only and is the fastest. **Zmq** uses TCP, for Bonsai on another computer (set the ZMQ fields under Advanced). Locked while acquiring. |
| **Stream label** | Raw | Tags the continuous signal for Bonsai. **Raw** reaches Bonsai's RawSamples node and **Filtered** reaches FilteredSamples. BonLink does not filter anything: choose Filtered only if a filter (for example Bandpass Filter) sits before this node. To get both, branch the chain into two BonLink nodes and address each one from Bonsai with `Endpoint = node:<id>`. Locked while acquiring. |
| **Channels** | *(empty)* | Which channels to send, counted from 0, for each incoming stream. Empty sends all channels. Examples: `0-15`, or `2,5,8-12` (order is kept). Locked while acquiring. |
| **Advanced...** | | Opens the advanced settings and connection details (see below). |
| status text | | `no Bonsai` while no Bonsai workflow is reading. `live, N lost` while one is reading, where N counts messages Bonsai missed because it fell behind (it should stay 0). `zmq, N lost` when the transport is ZMQ. Hover over it for details. |
| **Send continuous** | ON | Send the continuous signal to Bonsai. Turn it off if Bonsai only needs events, spikes or remote control. |
| **Send spikes** | ON | Send spike events arriving at this node to Bonsai's Spikes node. Needs a Spike Detector (or sorter) before BonLink. |
| **Send TTL events** | ON | Send TTL edges arriving at this node (board digital inputs, upstream event generators) to Bonsai's TtlEvents node. |
| **Board trigger** | OFF | For Bonsai's PulseTtl only: also ask an Open Ephys acquisition board to fire the pulse on its own digital output, skipping the output plugin's delay. The TTL event is sent either way. Boards that do not support the command ignore it. |

Hover over any control in Open Ephys to see the same explanation.

## Advanced settings

Click **Advanced...** to open a panel with the settings below and an information box.

| Setting | Default | Meaning |
|---|---|---|
| **Ring slot size** | 64 KiB | Largest single message (64 KiB to 1 MiB). Big blocks are split automatically, but one sample of every selected channel must fit (40 + channels × 2 bytes). The default suits up to ~30 000 channels. Locked while acquiring. |
| **Ring slot count** | 256 | How many messages shared memory holds while Bonsai is busy (64 to 1024). 256 slots is about 270 ms at 32-sample blocks. More slots cost memory (size × count), never latency. Shared memory only. Locked while acquiring. |
| **Wakeup batch** | 1 | Wake Bonsai every N continuous messages (1-256). 1 gives the lowest delay; use it for closed loop. Larger values save CPU. Events always wake Bonsai immediately. Locked while acquiring. |
| **ZMQ bind address** | 127.0.0.1 | Network interface for ZMQ. 127.0.0.1 means this computer only. Any other address (for example 0.0.0.0) is refused unless the `OEC_ZMQ_CURVE_SECRET` environment variable holds a CURVE key (see [configuration](configuration.md)). ZMQ only. |
| **ZMQ data port** | 5557 | TCP port Bonsai subscribes to for data. ZMQ only. |
| **ZMQ command port** | 5558 | TCP port that receives Bonsai's commands (recording, TTL). Must differ from the data port. ZMQ only. |

The information box shows:

- **Bonsai Endpoint for this node**: `node:<id>`. Type this into a Bonsai node's Endpoint
  setting when Open Ephys has more than one BonLink node. With one node, leave Endpoint empty.
- **Transport**, the **source** feeding this node, and how many **streams** it forwards.
- **Address**: the shared-memory region (`shm://...`) or the ZMQ addresses. A remote Bonsai
  needs the ZMQ addresses, written as `tcp://<this computer>:5557|tcp://<this computer>:5558`.
- **Bonsai**: `reading` or `not connected`, and how many messages Bonsai missed.

## What BonLink adds to the recording

- **BonLink TTL** event channel: every SetTtl/PulseTtl edge from Bonsai, exact to the sample. A
  Record Node after BonLink saves it in `events/BonLink-<id>.<stream>/TTL/`. In the `states`
  array, `+n` is line n-1 going high and `-n` is line n-1 going low.
- Recording commands from Bonsai act on **all** Record Nodes, like the Record button.
  When Bonsai sets a folder or a prefix, Open Ephys starts a new recording folder with that
  name.

## Common problems

| Symptom | Fix |
|---|---|
| Bonsai: "No running BonLink node found" | Open Ephys is not running, or BonLink is not in the signal chain. Add it and press ▶ (or let Bonsai start acquisition). |
| Bonsai: "No running BonLink node with id N" | Endpoint says `node:N` but no BonLink node has that id. Check the number in the node's title bar. |
| FilteredSamples gives nothing | Stream label is Raw. Set it to Filtered (with a filter before BonLink). |
| Spikes gives nothing | No Spike Detector before BonLink, the Spike Detector has no electrodes, or Send spikes is off. |
| Status shows `N lost` going up | Bonsai cannot keep up. Raise Ring slot count, send fewer channels, or lower the workload in the Bonsai workflow. |
| Settings are greyed out | They cannot change while acquisition runs. Stop acquisition (■) first. |
