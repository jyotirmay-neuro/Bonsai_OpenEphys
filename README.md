# OEconnect

OEconnect connects the Open Ephys GUI to Bonsai for live electrophysiology workflows.
Stream continuous signals, spikes and digital events into Bonsai, then use your
workflow to control acquisition, recording and TTL events in Open Ephys.

Use shared memory when both applications run on the same computer, or
authenticated ZeroMQ when they run on different computers.

## What you can do

- Visualize and process live channels in Bonsai, with channel names, units and calibration.
- Subscribe to raw or upstream-filtered signals and detected spikes.
- Start and stop acquisition and recording from a Bonsai workflow.
- Send TTL events to Open Ephys and route them through an output plugin to your equipment.
- Associate samples with per-stream clocks and monitor connection and data-loss indicators.

## Get started

1. Download the plugin for your operating system and
   [Bonsai.OEconnect.0.1.0.nupkg](https://github.com/jyotirmay-neuro/Bonsai_OpenEphys/releases/download/v0.1.0/Bonsai.OEconnect.0.1.0.nupkg)
   from the [release page](https://github.com/jyotirmay-neuro/Bonsai_OpenEphys/releases/latest).
2. Follow the [installation guide](docs/install.md) to install the Open Ephys plugin
   and add the package to Bonsai.
3. Place **BonLink** downstream of your source in Open Ephys and start acquisition.
4. In Bonsai, connect `RawSamples → ToMat`, run the workflow, and open the
   `ToMat` visualizer. Leave `Endpoint` empty for a single local session.

The plugin downloads include variants for **Open Ephys GUI 1.1.0** (`api-v10`)
and **0.6.7** (`api-v8`). The usual Bonsai desktop setup is **Windows x64**.
See [platform requirements](docs/status.md) before choosing another host.

## Choose a workflow

| Task | Guide |
|---|---|
| Install or update OEconnect | [Installation](docs/install.md) |
| Select channels, calibrate signals or control recording | [Configuration and usage](docs/configuration.md) |
| Look up a Bonsai node and its settings | [Bonsai node reference](docs/bonsai-nodes.md) |
| Look up a BonLink (Open Ephys) setting | [BonLink plugin reference](docs/bonlink-plugin.md) |
| Run a supplied Bonsai workflow | [Examples](examples/README.md) |
| Connect two computers | [Network setup](docs/configuration.md#connect-over-a-network) |
| Choose a plugin for your GUI | [Open Ephys versions](docs/oe-version-compatibility.md) |
| Measure closed-loop timing on your setup | [Latency measurement](docs/perf/closed_loop_latency.md) |
| Build a plugin or package from source | [Build instructions](docs/build.md) |
| Write a custom client | [Native SDK](libshared/oeconnect/README.md) and [protocol reference](docs/wire-protocol-explained.md) |

BonLink forwards the signals and events available at its position in the Open
Ephys chain. Add a spike detector upstream for spike events and an output plugin
downstream for physical TTL output. Recording state reports the GUI's requested
mode; confirm that recording has begun before relying on the first marker.

[Release notes](docs/release-notes/0.1.0.md) · [License](LICENSE) ·
[Report a problem](https://github.com/jyotirmay-neuro/Bonsai_OpenEphys/issues)
