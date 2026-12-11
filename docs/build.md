# Build OEconnect from source

Use the prebuilt [release downloads](install.md) for a standard installation.
Build from source when you need a custom Open Ephys GUI build or native client.

## Prerequisites

Install Git, CMake and a C/C++ toolchain. On Windows, use Visual Studio C++ build
tools 2022 or newer and PowerShell 7. On Linux or macOS, use GCC or Clang and
install the platform dependencies required by your Open Ephys GUI source.
Building the managed package also requires .NET SDK 10 as specified in
`global.json`.

Clone with submodules; the GitHub source ZIP does not include the GUI dependency:

```sh
git clone --recurse-submodules https://github.com/jyotirmay-neuro/Bonsai_OpenEphys.git
cd Bonsai_OpenEphys
```

For an existing clone, run `git submodule update --init --recursive`.

## Build the GUI plugin

From `plugin-openephys/OEconnect`, run one of these commands:

```powershell
pwsh ./build-oe-plugin.ps1 -Config Release
```

```sh
bash ./build-oe-plugin.sh --config Release
```

The scripts prepare the GUI headers and required host libraries, then write the
plugin to `plugin-openephys/OEconnect/dist-oe-plugin/api-v10/`. Install it using
the [plugin installation steps](install.md#1-install-the-open-ephys-plugin).

For another GUI source checkout, pass `-GuiDir <path>` to the PowerShell script
or `--gui-dir <path>` to the shell script. Output is placed under the matching
`api-vN` folder. On Windows, `-Generator` selects an installed CMake generator.
Build against the same GUI binary you intend to run.

## Build the native library

From the repository root:

```sh
cmake -S libshared/oeconnect -B libshared/oeconnect/build -DCMAKE_BUILD_TYPE=Release
cmake --build libshared/oeconnect/build --config Release
```

Windows output is `libshared/oeconnect/build/Release/oeconnect.dll` for a Visual
Studio generator. Linux and macOS output `liboeconnect.so` or
`liboeconnect.dylib` in the build directory. A host build produces a library
for that host architecture; it does not produce all six release variants.

## Build the Bonsai package

Build the native library first, then run from the repository root:

```sh
dotnet pack package-bonsai/Bonsai.OEconnect/src/Bonsai.OEconnect/Bonsai.OEconnect.csproj -c Release -o dist/nupkg
```

The package uses a staged native set in `package-bonsai/Bonsai.OEconnect/native/`
when present, otherwise the local native build. A local package therefore may
contain fewer platforms than the downloadable release package. Install your
resulting `.nupkg` through a local Bonsai package source.

## Check a source build

For native checks, configure with `-DOEC_BUILD_TESTS=ON`, rebuild, and run:

```sh
ctest --test-dir libshared/oeconnect/build -C Release --output-on-failure
```

For managed checks:

```sh
dotnet test --project package-bonsai/Bonsai.OEconnect/tests/Bonsai.OEconnect.Tests/Bonsai.OEconnect.Tests.csproj -c Release -f net10.0
```

These checks run without acquisition hardware. Check your source and output
plugins separately when using physical equipment.
