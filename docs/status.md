# Compatibility and limitations

OEconnect 0.1.0 uses wire protocol 1.2. Install the matching OE GUI plugin and
Bonsai package together to use all features.

## Supported platforms

| Component | Platforms |
|---|---|
| OE GUI plugin | Windows x64, Linux x64, macOS universal |
| GUI versions | Default build: 1.1.0 / API v10. Separate legacy build: 0.6.7 / API v8. |
| Native bridge library | Windows, Linux and macOS; x64 and ARM64 |
| Managed package | .NET Framework 4.7.2, .NET 8 and .NET 10 |
| Modern runtime | net10 binaries also tested on .NET 11 |

Windows GUI integration is tested with File Reader, OEconnect and Record Node.
GUI 0.6.7 has separate compile/link coverage. A matching plugin API number alone
does not establish host ABI compatibility: Windows plugins import JUCE symbols
from the GUI executable. Build against the actual host when using another GUI
build. See [GUI compatibility](oe-version-compatibility.md).

.NET 8 remains a legacy host target and is out of support. Prefer .NET 10 LTS
for new applications. Native ARM64 libraries do not establish ARM64 support for
Bonsai's OpenCV visualizers; those require compatible platform dependencies.
Use a serviced host runtime: .NET 10.0.16 or later, or .NET 11.0.1 or later.
The package pins the patched 10.0.16 JSON and legacy-host cryptography packages.

The native bridge targets macOS 11.0+ and glibc 2.34+ on Linux. These native
deployment floors do not extend the supported OS range of .NET or OpenCV.
CI tests run on the available hosted OS versions, not every older OS release.

## Data and control

- Raw and filtered sample streams describe the upstream signal chain. OEconnect
  forwards data; it does not filter or detect spikes.
- Channel selection uses zero-based indices/ranges, preserves order and removes
  duplicates. It is locked during acquisition. Large callbacks split along the
  sample axis while preserving all selected channels.
- Channel metadata includes original indices, names, units, bitVolts, stream
  identifiers and rates. ToPhysicalUnits and ToMicrovolts apply calibration
  after complete metadata arrives.
- Shared-memory rings reject incoming writes when full and report gaps in later
  data. Managed sample blocks own their buffers and remain valid after OnNext.
- Clock fits and UTC anchors are independent per stream and reset across
  acquisition epochs. Time conversion is unavailable until a fit is established.
- Acquisition and recording commands await terminal acknowledgements. Stale
  producer heartbeats terminate the session instead of leaving it connected.
- ZeroMQ binds loopback by default. Network access requires CURVE authentication
  and authorized client keys. Configure both command and data endpoints.

## Recording and TTL outputs

Recording acknowledgements and IsRecording report the GUI's requested mode.
Open Ephys opens files asynchronously; these values do not certify that the
writer has started buffering or that data is durable. An immediate marker can
precede buffering. Verify recorded samples before relying on a marker.

Timeout or cancellation cannot undo a command already posted to the GUI. Query
state before retrying a command that changes acquisition or recording state.

SetTtl and PulseTtl emit OE events. A downstream output plugin converts them
to physical lines. Keep a Record Node downstream to capture events. Acquisition
board, firmware and output-plugin compatibility belong to the installed Open
Ephys source/output plugins.

Software checks cover continuous streaming, metadata, clocks, recording files,
TTL events and restart. Physical outputs and input-to-output latency require
validation on your setup. No universal sub-millisecond latency guarantee is made.
See the [measurement procedure](perf/closed_loop_latency.md).
