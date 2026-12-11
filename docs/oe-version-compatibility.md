# Choose a plugin for your Open Ephys GUI

Each OEconnect plugin download includes two variants. Install the one built for
your GUI:

| Your GUI | Variant | Download |
|---|---|---|
| Open Ephys 1.1.0 | `api-v10` | Windows x64, Linux x64 or macOS universal ZIP |
| Open Ephys 0.6.7 | `api-v8` | The same operating-system ZIP, using its `api-v8` folder |
| Other API v10 builds, including 1.0.x | Build against that specific GUI | [Build instructions](build.md) |
| Open Ephys 0.5.x, 0.4.x and older | No supported build | Upgrade the GUI to use this release |

Choose the matching variant before copying it into the
[plugin directory](install.md#1-install-the-open-ephys-plugin). The Bonsai package
is the same for both supported GUI versions.

## If the plugin will not load

Check the GUI version in its About dialog and read the GUI log. An
`Invalid Plugin API version` message indicates that the wrong variant was
installed. Close the GUI, remove the incorrect OEconnect plugin and install the
matching file.

Even GUIs with the same plugin API number can differ in binary compatibility,
especially on Windows. If you use a custom GUI build, compile OEconnect against
that build's headers and import library. The build scripts accept `-GuiDir`
(PowerShell) or `--gui-dir` (shell) for an existing GUI source checkout.

For source-built hosts, Windows and Linux also scan `plugins/` beside the GUI
executable. A macOS application uses `Contents/PlugIns`. Keep only the intended
OEconnect version in the plugin locations used by that host.

## Acquisition hardware

Choose the Open Ephys source plugin that supports your board or probe. OEconnect
uses the streams supplied by that plugin, including separate DataStreams with
different sample rates. A native ARM64 client library does not add ARM64 support
to a GUI plugin or acquisition-board driver.

For physical TTL, configure a compatible output plugin downstream of OEconnect.
The optional direct board trigger requires a source plugin that accepts
`ACQBOARD TRIGGER` pulse messages. See [TTL setup](configuration.md#drive-a-physical-ttl-output).
