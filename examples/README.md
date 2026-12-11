# Example workflows

Install [Bonsai.OEconnect](../docs/install.md), then open a `.bonsai` file in the
Bonsai editor. Start acquisition in Open Ephys before running data workflows.
The examples use an empty `Endpoint` to select the newest local session; set an
explicit endpoint if you have more than one OEconnect node.

| Workflow | Purpose | Before running |
|---|---|---|
| [lfp_band_visualization.bonsai](lfp_band_visualization.bonsai) | Convert filtered blocks to a matrix for visualization and file output. | Put a filter upstream, set Stream label to Filtered, choose the required channels, and check the writer's output path. |
| [multi_subscriber_data_split.bonsai](multi_subscriber_data_split.bonsai) | Receive several data types through one shared session. | Enable the corresponding streams in OEconnect. |
| [record_with_ttl_marker.bonsai](record_with_ttl_marker.bonsai) | Request recording at workflow start and send a 2 ms marker on line 0 every 5 seconds. | Configure a downstream Record Node and, for a physical signal, an output plugin. |
| [closed_loop_spike_triggered_stim.bonsai](closed_loop_spike_triggered_stim.bonsai) | Send a 5 ms pulse on line 2 for spikes from electrode 12, unit 3. | Add a detector or sorter upstream, then change the electrode, unit and output line to suit your setup. |

## Display a signal

For a minimal first workflow, connect `RawSamples → ToMat` and open the `ToMat`
visualizer. For microvolts, insert `ToMicrovolts` before `ToMat`.

An Open Ephys chain for upstream-filtered signals is:

```text
Source → Bandpass Filter → OEconnect → Record Node
```

If you set OEconnect's **Stream label** to `Filtered`, select `FilteredSamples`
in Bonsai. OEconnect forwards the incoming data; it does not perform the filter.

## Recording and stimulation examples

The recording example has separate startup and periodic-marker branches. Its
first marker occurs after five seconds, which is an example interval rather
than a recording-readiness check. Confirm that the Record Node is writing
samples before relying on a marker, and stop recording explicitly when finished.

The spike example selects existing spike events; it does not detect spikes.
TTL commands produce Open Ephys events. Route those events through an output
plugin to drive a physical connector, and keep a Record Node downstream to
capture them. Configure routing and pulse limits for your equipment before
running a stimulation workflow.

The accompanying [closed-loop chain schematic](closed_loop_spike_triggered_stim.openephys.xml)
shows the processor order for the spike example. It is a schematic, rather than
a GUI settings file: create the chain in Open Ephys using your installed source,
detector and output plugins, then save it through the GUI.

See [configuration and usage](../docs/configuration.md) for channel selection,
recording control and troubleshooting.
