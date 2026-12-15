# Example builder

`ExampleBuilder` creates the workflows in [`examples/`](../../examples/README.md) from code, so every
setting is written in the form Bonsai reads back. Hand-written `.bonsai` files can silently lose
settings on load.

Build it with the .NET SDK (Windows, .NET Framework 4.7.2 targeting pack):

```powershell
dotnet build tools/examples/ExampleBuilder -c Release
```

Commands (run from the repository root):

| Command | What it does |
|---|---|
| `ExampleBuilder.exe generate examples` | Writes every example, then validates them. |
| `ExampleBuilder.exe validate examples` | Loads, builds and re-saves each file. It fails if a file is not exactly what Bonsai would write. |
| `ExampleBuilder.exe run <file> <seconds> [Type.Property=value ...]` | Runs a workflow against a live Open Ephys for the given time, then stops it the way Bonsai's Stop button does. It prints how many values each node produced and its last value. Overrides set a property first, for example `Threshold.ThresholdValue=50`. Files are written relative to the current folder. |

`ExampleBuilder.exe` is in `tools/examples/ExampleBuilder/bin/Release/net472/`.

Images in `examples/images/` come from the Bonsai editor:

```powershell
& "$env:LOCALAPPDATA\Bonsai\Bonsai.exe" "$PWD\examples\10_stimulus_heartbeat_recording.bonsai" --export-image "$PWD\examples\images\10_stimulus_heartbeat_recording.png"
```

Use full paths: Bonsai resolves relative paths against its own folder.
