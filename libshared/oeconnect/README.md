# liboeconnect native SDK

Use liboeconnect to build a custom OEconnect client in C or a language with C
interop. It provides frame validation, shared-memory access, session discovery,
producer notifications and sample-clock fitting. The Open Ephys plugin and
Bonsai package use the same library.

## Get the library

Download `liboeconnect-<rid>.zip` from the
[release page](https://github.com/jyotirmay-neuro/Bonsai_OpenEphys/releases/tag/v0.1.0).
Choose Windows, Linux or macOS and `x64` or `arm64` to match your process.
The ZIP includes the native library, headers and license.

Include headers from `include/oeconnect/` and link or load the supplied library.
On Windows, load `oeconnect.dll`; on Linux, `liboeconnect.so`; on macOS,
`liboeconnect.dylib`. These are 64-bit libraries. Native deployment requirements
are [listed here](../../docs/status.md).

## API reference

| Header | Purpose |
|---|---|
| `frame.h` | Packed frame structures, stream and command identifiers, validation and CRC |
| `ringbuf.h` | Region layout, ring attachment, frame publication and consumption |
| `shm.h` | Create, open and close named shared memory |
| `sidecar.h` | Read and write session-discovery descriptions |
| `hello.h` | Protocol version announcement |
| `drift.h` | Fit sample indices to host clock ticks |
| `wakeup.h` | Wait for producer notifications |
| `types.h`, `version.h` | Status codes and library/protocol versions |

Start with the [protocol reference](../../docs/wire-protocol-explained.md) for
frame fields and transport behavior. Use the exact region name advertised in
the session sidecar. Keep one producer and one consumer per ring; consumers
should release acquired slots promptly. A full ring rejects incoming writes
rather than overwriting unread data. A slot's borrowed memory is valid only
until the consumer releases it; copy data you need to retain.

Protocol 1.2 supplies per-stream channel metadata and clock epochs. Collect a
complete metadata generation before applying calibration, and keep clock fits
separate for each source and acquisition epoch.

## Build

From this directory:

```sh
cmake -S . -B build -DCMAKE_BUILD_TYPE=Release -DOEC_BUILD_TESTS=ON
cmake --build build --config Release
ctest --test-dir build -C Release --output-on-failure
```

A Visual Studio build writes `build/Release/oeconnect.dll` and its import library.
Linux and macOS write `build/liboeconnect.so` or `build/liboeconnect.dylib`.
`OEC_BUILD_SHARED=OFF` selects a static-only build; tests are optional through
`OEC_BUILD_TESTS`.

The library uses the C runtime and operating-system threading and shared-memory
APIs. Linux builds also link `librt`; macOS uses the corresponding system APIs.
See the [build guide](../../docs/build.md) for packaging and GUI builds.
