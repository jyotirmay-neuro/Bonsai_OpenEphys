# Install OEconnect

Install both the Open Ephys plugin and the Bonsai package from the
[OEconnect 0.1.0 release](https://github.com/jyotirmay-neuro/Bonsai_OpenEphys/releases/tag/v0.1.0).
No compiler is needed for the downloads below.

## Requirements

For the Bonsai desktop workflow, use a 64-bit Windows environment with
Bonsai.Core and Bonsai.Dsp 2.9.3. Choose Open Ephys GUI 1.1.0 or 0.6.7 and
install its matching plugin variant. Keep the GUI's required Visual C++ runtime installed.
The .NET Framework package target requires .NET Framework 4.7.2 or later.

The package also supplies native libraries for Linux and macOS and for ARM64
hosts. These libraries are intended for compatible applications; they do not
install the Bonsai editor or supply ARM64 OpenCV visualizers. See
[platform requirements](status.md) for details.

## Download

| File | Use |
|---|---|
| [Windows plugin](https://github.com/jyotirmay-neuro/Bonsai_OpenEphys/releases/download/v0.1.0/BonLink-plugin-windows.zip) | Open Ephys on Windows x64 |
| [Linux plugin](https://github.com/jyotirmay-neuro/Bonsai_OpenEphys/releases/download/v0.1.0/BonLink-plugin-linux.zip) | Open Ephys on Linux x64 |
| [macOS plugin](https://github.com/jyotirmay-neuro/Bonsai_OpenEphys/releases/download/v0.1.0/BonLink-plugin-macos.zip) | Open Ephys on Intel or Apple Silicon Macs |
| [Bonsai package](https://github.com/jyotirmay-neuro/Bonsai_OpenEphys/releases/download/v0.1.0/Bonsai.OEconnect.0.1.0.nupkg) | Bonsai.OEconnect operators and native libraries |
| [Offline guide](https://github.com/jyotirmay-neuro/Bonsai_OpenEphys/releases/download/v0.1.0/OEconnect-0.1.0-guide.zip) | Documentation and example workflows |

The release also offers `liboeconnect-<rid>.zip` for custom native clients and
`SHA256SUMS.txt` for verifying downloads. The Bonsai package is distributed on
GitHub only; it is not listed on NuGet.org.

## 1. Install the Open Ephys plugin

Close Open Ephys, extract the plugin ZIP, and choose one variant:

| Open Ephys GUI | Folder in the ZIP |
|---|---|
| 1.1.0 | `api-v10` |
| 0.6.7 | `api-v8` |

Copy the plugin from that folder to your per-user plugin directory. Replace
`N` below with `10` or `8` to match the chosen variant.

| Platform | Destination | Plugin |
|---|---|---|
| Windows | `%LOCALAPPDATA%\Open Ephys\plugins-apiN\` | `BonLink.dll` |
| Linux | `~/.config/open-ephys/plugins-apiN/` | `BonLink.so` |
| macOS | `~/Library/Application Support/open-ephys/plugins-apiN/` | Entire `BonLink.bundle` folder |

Create the destination if needed and retain the supplied license files. For
GUI 1.1.0 on Windows, run this from the extracted ZIP folder:

```powershell
$destination = Join-Path $env:LOCALAPPDATA 'Open Ephys/plugins-api10'
New-Item -ItemType Directory -Force -Path $destination | Out-Null
Copy-Item './api-v10/BonLink.dll' $destination
```

Restart Open Ephys. Find **BonLink** under **Sinks** and place it downstream
of your acquisition source and before the Record Node. Every setting is explained
in the [BonLink plugin reference](bonlink-plugin.md).

> **Upgrading from an earlier build?** The Open Ephys plugin used to be called
> *OEconnect* (`OEconnect.dll`). Delete the old file from the plugin folder. A saved
> signal chain that contains an "OEconnect" node will not load it: remove that node
> and add **BonLink** in its place. The Bonsai package keeps its name,
> Bonsai.OEconnect. For other GUI builds or application-local plugin
locations, see [Open Ephys version compatibility](oe-version-compatibility.md).

## 2. Install the Bonsai package

1. Put the downloaded `.nupkg` in a folder you will use as a local package source.
2. In Bonsai, open **Tools → Manage Packages → Settings** and add that folder
   as a package source.
3. Keep the normal Bonsai and NuGet feeds enabled so dependencies can be installed.
4. Select the local source and install **Bonsai.OEconnect**.
5. Restart Bonsai and search for `RawSamples` in the toolbox.

Use the package manager to install the package and its dependencies together.

## 3. Display your first signal

1. In Open Ephys, connect your source to BonLink and start acquisition.
2. In Bonsai, connect `RawSamples → ToMat` and leave `Endpoint` empty.
3. Run the workflow and open the `ToMat` visualizer. Rows represent channels;
   columns represent samples.
4. Add `OpenEphysSession` to monitor `IsConnected`, `FrameCount` and `DropCount`.

For calibrated microvolts, use `RawSamples → ToMicrovolts → ToMat`.
See [configuration and usage](configuration.md) to select channels, record data,
route TTL events or connect to a remote computer.

## Update an existing installation

Close both applications before replacing files. Replace the Open Ephys plugin
with the correct variant and reinstall the matching Bonsai package through its
package manager. Remove older manually copied OEconnect assemblies or native
libraries from the application folder if they shadow the installed package.

If you installed an earlier download of **0.1.0**, download the current files
again and compare them with `SHA256SUMS.txt`. The package version is unchanged,
so an existing NuGet cache may still contain the earlier download. Uninstall the
package, clear the cached `Bonsai.OEconnect/0.1.0` entry, and reinstall from your
updated local source. Close other .NET applications before clearing a shared cache.

Modern .NET hosts should use .NET 10.0.16+ or .NET 11.0.1+. The current package
includes the updated JSON and cryptography dependencies described in the
[release notes](release-notes/0.1.0.md).

To remove OEconnect, uninstall the Bonsai package through Manage Packages and,
with Open Ephys closed, remove the BonLink plugin from its plugin directory.

## Troubleshooting

| Symptom | Check |
|---|---|
| BonLink is missing from Open Ephys | Confirm the GUI version, plugin variant, destination and 64-bit architecture. Check the GUI log for a loading error. |
| Bonsai has no OEconnect operators | Confirm the package is installed in the environment you opened, then restart Bonsai. Reinstall through the package manager if necessary. |
| A native library cannot load | Check the process architecture and dependencies against [platform requirements](status.md). Remove stale manually copied libraries. |
| The workflow connects but shows no samples | Start acquisition, enable continuous streaming, and match `RawSamples` or `FilteredSamples` to the plugin's stream label. |
| The wrong session connects | Set an explicit `Endpoint`; see [session selection](configuration.md#choose-a-session). |

For other connection, recording and output problems, see
[usage troubleshooting](configuration.md#troubleshooting).
