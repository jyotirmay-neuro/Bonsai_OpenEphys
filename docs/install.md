# Installing OEconnect

Two artifacts, installed independently:

| Artifact | Goes into |
|---|---|
| OE GUI plugin (`OEconnect.dll` / `.so` / `.bundle`) | The Open Ephys GUI `plugins` folder |
| `Bonsai.OEconnect.<version>.nupkg` | Bonsai, via a local package source |

Version 0.1.0 uses wire protocol 1.2. Install the matching plugin and Bonsai
package together. Release packages include native libraries for Windows, Linux
and macOS on x64 and ARM64. The GUI plugins are Windows/Linux x64 and macOS
universal; ARM64 native library support does not establish ARM64 support for
Bonsai's OpenCV visualizers.

Use a **64-bit Bonsai environment** with Bonsai.Core and Bonsai.Dsp 2.9.3.
32-bit x86 binaries are not supplied. Native macOS libraries target macOS 11.0
or later; Linux libraries require glibc 2.34 or later. Managed runtimes and
visualizers have their own platform requirements. The declared deployment floor
is checked in the binaries; runtime tests run on the hosted CI operating systems.

## Download prebuilt binaries

Grab the latest release — no build toolchain required. One download per OS; each
zip carries **both** supported GUI variants. These links always point at the
newest release:

| Platform | OE GUI plugin (all variants) |
|---|---|
| **Windows** x64 | [OEconnect-plugin-windows.zip](https://github.com/jyotirmay-neuro/Bonsai_OpenEphys/releases/latest/download/OEconnect-plugin-windows.zip) |
| **Linux** x64 | [OEconnect-plugin-linux.zip](https://github.com/jyotirmay-neuro/Bonsai_OpenEphys/releases/latest/download/OEconnect-plugin-linux.zip) |
| **macOS** | [OEconnect-plugin-macos.zip](https://github.com/jyotirmay-neuro/Bonsai_OpenEphys/releases/latest/download/OEconnect-plugin-macos.zip) |

**Bonsai package (all OS):**
[Bonsai.OEconnect.0.1.0.nupkg](https://github.com/jyotirmay-neuro/Bonsai_OpenEphys/releases/download/v0.1.0/Bonsai.OEconnect.0.1.0.nupkg)
· or browse the [latest release](https://github.com/jyotirmay-neuro/Bonsai_OpenEphys/releases/latest)

### Which variant do I install?

A plugin binary loads into exactly one GUI API version — the GUI's
`PluginManager` rejects any mismatch (`Invalid Plugin API version` in the
console, and the plugin silently does not appear). Each zip lays both variants
out side by side; pick the folder that matches the GUI you run:

| Your Open Ephys GUI | Plugin API | Use the file in the zip |
|---|---|---|
| **1.1.0** | v10 | `api-v10/OEconnect.<ext>` |
| **0.6.7** | v8 | `api-v8/OEconnect.<ext>` |
| 0.5.x / 0.4.x and older | — | not supported — see [oe-version-compatibility.md](oe-version-compatibility.md) |

`<ext>` is `dll` on Windows, `so` on Linux, `bundle` on macOS. Not sure of your
GUI version? It is in the GUI's title bar and under **Help ▸ About**.

The `.nupkg` bundles the native `oeconnect` library for all three OS and is the
same regardless of GUI version. Full version rationale:
[oe-version-compatibility.md](oe-version-compatibility.md).

---

## 1. Open Ephys GUI plugin

Close the GUI before copying the plugin. Extract the ZIP and copy only the
plugin matching your GUI, keeping the supplied license files. The current GUI
scans these per-user directories (`N` is `10` or `8`):

| Platform | Plugin directory |
|---|---|
| Windows | `%LOCALAPPDATA%\Open Ephys\plugins-apiN\` |
| Linux | `~/.config/open-ephys/plugins-apiN/` |
| macOS | `~/Library/Application Support/open-ephys/plugins-apiN/` |

For GUI 1.1.0 on Windows, run from the extracted ZIP folder:

```powershell
$destination = Join-Path $env:LOCALAPPDATA 'Open Ephys/plugins-api10'
New-Item -ItemType Directory -Force -Path $destination | Out-Null
Copy-Item './api-v10/OEconnect.dll' $destination
```

On Linux, copy `api-v10/OEconnect.so` to the directory above. On macOS,
copy the entire `api-v10/OEconnect.bundle`, preserving its directory structure.
Replace `10` with `8` and use the `api-v8` file for GUI 0.6.7. Windows/Linux
source builds also scan `plugins/` beside the executable; a macOS app scans
`Contents/PlugIns`. Use that application-local location for a source-built host.

The plugin embeds its bridge and ZeroMQ libraries. A Windows install still
needs the host's Visual C++ runtime. See the upstream
[GUI installation guide](https://open-ephys.github.io/gui-docs/User-Manual/Installing-the-GUI.html).

Restart the GUI. **OEconnect** appears under the *Sinks* category. Drop it
downstream of an acquisition source:

```
[Acquisition Source] → [OEconnect]
```

> The DLL must match the ABI of the GUI it was compiled against (this repo's
> `external/plugin-GUI` submodule, plugin API v10). A different GUI binary may
> refuse to load it.

---

## 2. Bonsai package

The `.nupkg` contains the managed operators (`net472`, `net8.0`, `net10.0`) and the native
libraries under `runtimes/<rid>/native/` for all six supported OS/architecture
pairs. The package manager selects the appropriate runtime for the host.

**Via a local package source (recommended):**

1. Bonsai → **Tools ▸ Manage Packages ▸ Settings** (gear icon).
2. Add a package source pointing at your output folder, e.g.
   a folder containing your downloaded `.nupkg` file. Keep the usual Bonsai
   and NuGet feeds enabled so dependencies can be resolved.
3. Switch the source dropdown to it and install **Bonsai.OEconnect**.
4. Restart Bonsai. The operators appear under the **OEconnect** toolbox group.

Use the package manager so Bonsai installs and registers all dependencies.
The `.nupkg` is distributed on GitHub; this release is not listed on NuGet.org.
Bonsai's desktop workflow is Windows-based. Native libraries for other OSes are
also supplied for compatible managed hosts; they do not install a Bonsai editor
or OpenCV visualization dependencies.

### If no operators show up

Bonsai decides whether a package is a "Bonsai package" by matching the
`Bonsai` tag **case-sensitively**. Without it the package installs and the
assembly resolves, but the toolbox never scans it.

With Bonsai closed, inspect `Bonsai.config` beside your environment's
`Bonsai.exe`. It should contain, inside
`<AssemblyReferences>`:

```xml
<AssemblyReference assemblyName="Bonsai.OEconnect" />
```

If it is missing, either reinstall a package whose `PackageTags` include
`Bonsai` (capital B), or add that line by hand — **with Bonsai closed**, or it
will overwrite the file on exit.

---

## 3. Verify end to end

1. Start acquisition in the OE GUI with the OEconnect sink in the chain.
2. In Bonsai, build:

   ```
   RawSamples  →  ToMat  →  (right-click ToMat → Visualizer)
   ```

   Leave `Endpoint` empty — Bonsai auto-discovers the running session via the
   sidecar in `%TEMP%\oeconnect\sessions\` and checks its heartbeat.

3. Add an `OpenEphysSession` node: `IsConnected` true, `FrameCount` rising
   (≈940 /s at 30 kHz), `DropCount` zero.

Troubleshooting lives in [configuration.md § 8](configuration.md#8-troubleshooting).

---

## 4. Cross-machine (ZMQ)

Shared memory is host-local. To run Bonsai on a different machine, set
**Transport** to `Zmq` in the plugin editor and give a routable **ZMQ bind
address**.

A non-loopback bind is **refused** unless the OE machine has a CURVE key set
before the GUI launches:

```powershell
$env:OEC_ZMQ_CURVE_SECRET = "<server 40-char Z85 secret key>"
$env:OEC_ZMQ_AUTHORIZED_CLIENT = "<client 40-char Z85 public key>"
```

Then point Bonsai's `Endpoint` at both sockets:

```
tcp://<oe-host>:5557|tcp://<oe-host>:5558
```

Note the `|` — the data and command endpoints are both required. Configure the
authorized client keys as described in [configuration.md](configuration.md).
Measure latency on your deployment; network and host buffering affect it.

## Updating or removing

Stop acquisition and close both applications. Replace the GUI plugin with the
matching 0.1.0 variant and update the Bonsai package through its package manager.
Back up workflows before updating. To remove OEconnect, uninstall its Bonsai
package and delete its plugin file from the directory where you installed it.

The 0.1.0 macOS native downloads were refreshed to correct their deployment
targets. If you installed an earlier 0.1.0 download, replace the downloaded
package and reinstall using a fresh package cache or environment. Compare its
checksum with the current release rather than relying on the version alone.
The refreshed package also raises the JSON and .NET 8 cryptography dependencies
to 10.0.16 for the December security update. Update .NET 10 hosts to 10.0.16+
and .NET 11 hosts to 11.0.1+; Framework hosts should install current OS servicing.

## Verify downloads

Download `SHA256SUMS.txt` alongside the release files. On Windows, use
`Get-FileHash -Algorithm SHA256 <downloaded-file>` and compare the result.
On Linux run `sha256sum -c SHA256SUMS.txt` from a folder containing all listed
files; on macOS use `shasum -a 256 -c SHA256SUMS.txt`.

See [Bonsai environments](https://bonsai-rx.org/docs/articles/environments.html)
for portable installations and package sources. For usage, continue with the
[configuration guide](configuration.md) and [example workflows](../examples/README.md).
