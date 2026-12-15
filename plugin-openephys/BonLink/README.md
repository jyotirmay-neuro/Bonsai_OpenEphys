# BonLink plugin for Open Ephys

The BonLink sink sends Open Ephys signals and events to Bonsai and accepts
acquisition, recording and TTL commands from Bonsai workflows.

## Install and connect

Download the plugin for your operating system from the
[release page](https://github.com/jyotirmay-neuro/Bonsai_OpenEphys/releases/tag/v0.1.0).
Choose `api-v10` for GUI 1.1.0 or `api-v8` for GUI 0.6.7, then follow the
[installation guide](../../docs/install.md).

Place BonLink downstream of the signals and events you want to receive:

```text
Acquisition source → Optional filter or spike detector → BonLink → Record Node
```

Start acquisition and run `RawSamples → ToMat` in Bonsai. Use `FilteredSamples`
if the plugin's **Stream label** is `Filtered`. Leave the Bonsai `Endpoint`
empty for one local session.

## Configure the stream

The editor lets you select continuous, spike and TTL-event streams, choose
channels, configure buffering, and select shared memory or ZeroMQ. Shared memory
is the default local connection; authenticated ZeroMQ supports remote clients.

BonLink forwards incoming data. Add filtering or spike detection upstream.
TTL commands produce downstream Open Ephys events; use a compatible output
plugin to turn those events into physical signals. Keep a Record Node downstream
if you want the output events in the recording.

See the [BonLink plugin reference](../../docs/bonlink-plugin.md) for every
setting, [configuration and usage](../../docs/configuration.md) for network
authentication and troubleshooting, and
[GUI compatibility](../../docs/oe-version-compatibility.md) to choose a build.

## Build for a custom GUI

Follow the [source build guide](../../docs/build.md). The scripts support an
existing GUI source checkout through `-GuiDir` (PowerShell) or `--gui-dir`
(shell). Build against the exact GUI you intend to use.
