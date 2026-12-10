# OEconnect

Bidirectional, low-latency bridge between the Open Ephys GUI and Bonsai-rx.

- **Same-host tier:** lock-free shared-memory ring buffers.
  A full ring rejects incoming writes and reports the gap on subsequent data.
- **Network tier:** ZeroMQ over loopback or LAN for cross-machine deployments.
- **Secure by default:** the ZMQ transport binds loopback only; any
  network-reachable bind requires CURVE authentication or refuses to start.

> **Version 0.1.0 uses wire protocol 1.2.** See
> [compatibility and limitations](docs/status.md) for platform coverage and
> [configuration](docs/configuration.md) for LAN authentication.
> Continuous data streaming, recording control, clock sync and TTL output all work
> end to end. TTL reaches hardware via OE's event bus plus a downstream output
> plugin (board-agnostic). Spike and TTL-event streams are republished from OE's
> event bus. The default GUI is 1.1.0; older GUIs use separate builds,
> see [`docs/oe-version-compatibility.md`](docs/oe-version-compatibility.md).

## Quick start

1. **Download prebuilt binaries** for Windows, Linux or macOS from the
   [latest release](https://github.com/jyotirmay-neuro/Bonsai_OpenEphys/releases/latest)
   — no build toolchain needed. (Or [build from source](#build).) Full steps:
   [`docs/install.md`](docs/install.md#download-prebuilt-binaries).
2. Copy the OE plugin (`OEconnect.dll` / `.so` / `.bundle`) into the OE GUI
   `plugins` folder, restart the GUI, and drop the **OEconnect** sink into your
   signal chain, downstream of an acquisition source.
3. Install `Bonsai.OEconnect.nupkg` into Bonsai — see [`docs/install.md`](docs/install.md).
4. Start acquisition in OE. In Bonsai, build:

   ```
   RawSamples  →  ToMat  →  (right-click ToMat → Visualizer)
   ```

   Leave `Endpoint` empty and Bonsai auto-discovers the running session.

Option-by-option walkthrough, including which settings are compatible with which:
[`docs/configuration.md`](docs/configuration.md).

## How it works

Data always flows **OE → Bonsai**; commands always flow **Bonsai → OE**. Bonsai
never talks to acquisition-board firmware directly — every hardware action
crosses the plugin, so the OE recording captures the bridge's output events.

The wire format is a frozen, authoritative v1 protocol that all three artifacts
(`liboeconnect`, the OE plugin, the Bonsai package) conform to; the protocol
version lives in `OEC_PROTOCOL_VERSION_{MAJOR,MINOR}` (`version.h`) and CI gates
any drift in the frame/ring/shm/sidecar headers. For the full walkthrough — frame
layout, the lock-free rings, clock sync, and the ZMQ path — see
[`docs/wire-protocol-explained.md`](docs/wire-protocol-explained.md).

## Repository layout

```
libshared/oeconnect/               ← C ABI shared library (frames, rings, drift)
plugin-openephys/OEconnect/        ← C++/JUCE plugin for the OE GUI
package-bonsai/Bonsai.OEconnect/   ← .NET Bonsai package
examples/                          ← OE signal chains + Bonsai workflows
docs/                              ← installation, configuration, compatibility
ci/                                ← CI helper scripts
```

## Build

Windows: Visual Studio C++ build tools (2022 or newer), CMake and .NET SDK 10.
The plugin script uses CMake's installed toolchain; `-Generator` can select one
explicitly. On Linux/macOS, use `build-oe-plugin.sh` with GCC/Clang and the
Open Ephys GUI's platform dependencies.
Managed targets are .NET Framework 4.7.2, .NET 8 and .NET 10 LTS.

Start from a recursive Git clone; GitHub's source ZIP does not contain the GUI
submodule:

```sh
git clone --recurse-submodules https://github.com/jyotirmay-neuro/Bonsai_OpenEphys.git
cd Bonsai_OpenEphys
```

**OE plugin** — two stages: build the GUI once, then the plugin against it.

```powershell
git submodule update --init --recursive
cd plugin-openephys/OEconnect
pwsh ./build-oe-plugin.ps1 -Config Release
# -> dist-oe-plugin/api-v10/OEconnect.dll
```

**Bonsai package** — bundles the native `oeconnect.dll`, so build that first.

```powershell
cmake -S libshared/oeconnect -B libshared/oeconnect/build
cmake --build libshared/oeconnect/build --config Release
dotnet pack package-bonsai/Bonsai.OEconnect/src/Bonsai.OEconnect/Bonsai.OEconnect.csproj `
        -c Release -o dist/nupkg
# -> dist/nupkg/Bonsai.OEconnect.<version>.nupkg
```

Per-subsystem detail:
[libshared](libshared/oeconnect/README.md) ·
[plugin](plugin-openephys/OEconnect/README.md) ·
[package](package-bonsai/Bonsai.OEconnect/README.md)

## Tests

```powershell
# C core (39 tests)
cmake -S libshared/oeconnect -B libshared/oeconnect/build -DOEC_BUILD_TESTS=ON
cmake --build libshared/oeconnect/build --config Release
ctest --test-dir libshared/oeconnect/build -C Release --output-on-failure

# Plugin (33 tests)
cmake -S plugin-openephys/OEconnect -B plugin-openephys/OEconnect/build -DOEC_PLUGIN_BUILD_TESTS=ON
cmake --build plugin-openephys/OEconnect/build --config Release
ctest --test-dir plugin-openephys/OEconnect/build -C Release --output-on-failure

# Bonsai package (51 tests per target, including the required synthetic round trip)
dotnet test --project package-bonsai/Bonsai.OEconnect/tests/Bonsai.OEconnect.Tests/Bonsai.OEconnect.Tests.csproj -c Release -f net10.0
```

## Documentation

| Document | Purpose |
|---|---|
| [docs/status.md](docs/status.md) | **What actually works today.** Start here. |
| [docs/wire-protocol-explained.md](docs/wire-protocol-explained.md) | The wire protocol explained end to end — frame, rings, sync, ZMQ |
| [docs/oe-version-compatibility.md](docs/oe-version-compatibility.md) | Which OE GUI versions and boards are supported, and why |
| [docs/configuration.md](docs/configuration.md) | Every option, compatibility matrix, troubleshooting |
| [docs/perf/closed_loop_latency.md](docs/perf/closed_loop_latency.md) | Latency measurement procedure |
| [docs/install.md](docs/install.md) | Installing the built artifacts |
