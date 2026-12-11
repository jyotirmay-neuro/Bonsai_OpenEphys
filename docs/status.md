# Platform requirements and compatibility

Install the OEconnect 0.1.0 plugin and Bonsai package together for protocol 1.2
features, including channel metadata and recording-state snapshots.

## Choose your host

| Component | Available builds |
|---|---|
| Open Ephys plugin | Windows x64, Linux x64, macOS universal (Intel and Apple Silicon) |
| Open Ephys versions | GUI 1.1.0 / API v10 and GUI 0.6.7 / API v8 |
| Native client library | Windows, Linux and macOS, each on x64 and ARM64 |
| Managed assemblies | .NET Framework 4.7.2, .NET 8 and .NET 10; .NET 10 assemblies can also run on .NET 11 |
| Bonsai desktop environment | Windows x64, Bonsai.Core and Bonsai.Dsp 2.9.3 |

The native library requires **macOS 11.0+** or **glibc 2.34+** on Linux.
Your .NET host, Open Ephys GUI and OpenCV installation may require a newer OS.
Native ARM64 libraries do not supply an ARM64 Bonsai editor or compatible OpenCV
visualizers. The supplied OpenCV dependency is intended for the Windows x64
Bonsai workflow.

For modern managed applications, use a serviced **.NET 10.0.16+** or
**.NET 11.0.1+** runtime. .NET 8 remains a legacy target and is out of support.
See the [Open Ephys version guide](oe-version-compatibility.md) if your GUI differs
from the supplied builds.

## Hardware and signal routing

OEconnect receives data through Open Ephys. Board, probe and firmware support
therefore depend on your installed Open Ephys source plugin. Channel names,
units and calibration come from that source's metadata.

- Filtering belongs upstream of OEconnect. Stream label identifies the incoming signal.
- Spike streams need an upstream detector or sorter.
- Physical TTL outputs need a compatible downstream output plugin, or a source
  plugin that supports the optional direct pulse trigger.
- Put a Record Node downstream to record OEconnect's output events.

Check physical outputs and closed-loop timing on your equipment before relying
on them experimentally. Timing varies with the source, operating system,
workflow and output device; there is no fixed input-to-output latency guarantee.

## Recording, buffering and clocks

Recording state reflects the GUI's requested mode. File creation and buffering
can start later, so confirm recorded samples before sending an essential marker.
A timeout or cancellation cannot undo a command already posted to Open Ephys.

Buffers are finite. A full shared-memory ring rejects incoming frames and marks
a subsequent gap. Network transport can also lose data without an exact loss
count. Monitor `OpenEphysSession` and reduce workload if drops increase.

Clock conversion is independent for each stream and acquisition epoch. It is
unavailable until enough synchronization information has arrived. For an
external stimulus or device, measure timing on your actual setup using the
[latency guide](perf/closed_loop_latency.md).

For settings and workflows, see [configuration and usage](configuration.md).
