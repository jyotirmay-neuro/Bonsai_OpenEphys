# OEconnect protocol reference

This reference is for custom client authors. For Bonsai setup and workflows,
see [configuration and usage](configuration.md).

OEconnect 0.1.0 uses protocol **1.2**. Data and events flow from Open Ephys to the
client; commands flow to Open Ephys and receive cookie-matched acknowledgements.
Packed C definitions are available in
[frame.h](../libshared/oeconnect/include/oeconnect/frame.h),
[hello.h](../libshared/oeconnect/include/oeconnect/hello.h) and
[ringbuf.h](../libshared/oeconnect/include/oeconnect/ringbuf.h).

## Frame header

Each frame has a 32-byte packed, little-endian header followed by `payload_len`
bytes. Do not decode transport-slot padding as payload.

| Offset | Type | Field | Meaning |
|---|---|---|---|
| 0 | u32 | magic | `0x3143454F`, the bytes `OEC1` |
| 4 | u8 | version_major | Protocol major version |
| 5 | u8 | version_minor | Protocol minor version |
| 6 | u16 | stream_id | Payload type |
| 8 | u32 | payload_len | Payload byte count |
| 12 | u64 | sample_index | Sample index associated with this frame |
| 20 | u64 | host_qpc_ticks | Host monotonic performance-counter ticks |
| 28 | u16 | flags | Bit 0: continuation; bit 1: preceding data loss |
| 30 | u16 | crc16 | Payload CRC-16; zero retains the legacy disabled-CRC meaning |

Validate lengths, version and any nonzero CRC before decoding. Unknown additive
stream types can be skipped. A different major version is incompatible.
The CRC is CRC-16/CCITT-FALSE over the payload: polynomial `0x1021`, initial
value `0xFFFF`, no reflection and no final XOR.

## Stream identifiers

| ID | Stream | Payload |
|---|---|---|
| `0x0001` | RAW_BLOCK | Block subheader followed by channel-major samples |
| `0x0002` | FILTERED_BLOCK | The same layout, labelled as upstream-filtered data |
| `0x0003` | SPIKE | Electrode, unit, threshold and waveform |
| `0x0004` | TTL_EVENT | Line, edge and board identifier |
| `0x0010` | SYNC | Clock frequency, primary sample rate and optional stream descriptors |
| `0x0011` | CHANNEL_META | Paged channel names, units, calibration and geometry |
| `0x0012` | STREAM_CLOCK | Per-source acquisition epoch and clock anchor |
| `0x0013` | STATE | Paged acquisition and recording state |
| `0x0020` | CMD | Command identifier, request cookie and arguments |
| `0x0021` | ACK | Request cookie and command status |
| `0x0022` | ERROR | Error code and message |
| `0x0030` | HELLO | Protocol, plugin and library versions |

### Continuous blocks

The payload begins with an 8-byte packed subheader:

| Type | Field |
|---|---|
| u16 | n_channels |
| u16 | n_samples |
| u8 | dtype: 0 = int16, 1 = float32, 2 = reserved int32 |
| u8 | source_id |
| u16 | Acquisition epoch in protocol 1.2; reserved in earlier versions |

Samples follow in channel-major order: all samples of channel 0, then channel 1,
and so on. `source_id` identifies a DataStream within this OEconnect session.
Different sources can have different sample rates and independent sample indices.

For example, 256 channels × 32 int16 samples use an 8-byte subheader plus 16,384
sample bytes. Including the frame header, the frame is 16,424 bytes.

Large continuous callbacks split along the sample axis into complete frames,
retaining all selected channels in each frame. One sample across all selected
channels must fit the frame capacity.

### Metadata and clocks

`SYNC` starts with a 16-byte head: `qpc_freq_hz` (u64) and the primary sample
rate (f64). Optional 11-byte descriptors contain source ID (u8), channel count
(u16) and sample rate (f64).

Protocol 1.2 adds these packed payloads:

| Stream | Layout |
|---|---|
| CHANNEL_META | 22-byte head: generation u32, source u8, stream count u8, first/count/total channel u16, OE stream ID u16, rate f64. Each 92-byte entry has original index u32, bitVolts f64, name[64] and units[16]. |
| STREAM_CLOCK | 32 bytes: source u8, acquisition epoch u16, reserved u8, block sample count u32, QPC frequency u64, rate f64, UTC Unix nanoseconds u64. |
| STATE | 720-byte head: request cookie u32, generation u32, total/first/count nodes u16, acquiring/recording u8, board[64], prefix[128], parent directory[512]. Up to four 520-byte entries contain node ID i32, recording number i32 and directory[512]. |

Fixed strings are NUL-terminated UTF-8. Assemble all pages of a generation before
publishing a metadata or state snapshot. Metadata is periodically replayed for
late subscribers. State supports up to 1024 Record Nodes.

Keep sample-to-clock fits separate for each source and acquisition epoch. Use
the matching stream's rate and clock anchor; the clocks of different sources
are not interchangeable. Recording state reports GUI mode rather than writer
buffering or disk durability.

## Commands and acknowledgements

| Command ID | Command |
|---|---|
| `0x0001` | START_RECORD |
| `0x0002` | STOP_RECORD |
| `0x0003` | SET_TTL |
| `0x0004` | PULSE_TTL |
| `0x0005` | START_ACQ |
| `0x0006` | STOP_ACQ |
| `0x0007` | GET_STATE |

ACK statuses are `OK` (0), `PENDING` (1), `COMPLETED` (2), `BUSY` (3),
`NOT_SUPPORTED` (4), `BAD_ARG` (5), `TIMEOUT` (6) and `INTERNAL` (7).
An ACK payload contains cookie u32 followed by status u16.
Correlate replies by cookie and retain pending requests until terminal completion
or timeout. Register the pending request before sending it. Timeout or client
cancellation does not undo a command already posted to the GUI.

CMD payloads begin with command ID u16 and cookie u32. SET_TTL arguments are
line u8 and edge u8. PULSE_TTL adds width in microseconds u32. START_RECORD
arguments are directory length u16, directory UTF-8 bytes, prefix length u16
and prefix UTF-8 bytes. The other commands have no arguments. Command frames
must fit the 4096-byte control slot, including the frame header.

TTL_EVENT payloads contain line u8, edge u8, board ID u8 and one padding byte.
SPIKE payloads contain electrode u16, unit u16, threshold f32 and int16 waveform
values; derive the waveform length from the payload byte count.

## Shared-memory transport

Read session descriptions from the system temporary directory under
`oeconnect/sessions/`. Copy the exact `shm_region` value; region names contain
random components. The region starts with a 4 KiB header followed by data,
command and acknowledgement rings. Each ring has one producer and one consumer.

Default data geometry is 256 slots of 64 KiB. Command and ACK rings each have
64 slots of 4 KiB. Use the SDK's region-size and attachment helpers rather than
assuming offsets from the defaults. Validate the advertised geometry against
the mapped region size before reading.

A full ring rejects incoming writes and preserves unread slots. A later frame
carries `LOST_DATA`. Legacy continuation frames can span up to four slots and
carry one CRC over the complete payload. Continuous data normally uses complete
single-slot chunks instead.

Producer notifications reduce polling. Larger wakeup batches may add delay;
events and ACKs notify immediately. Known heartbeat stamps older than five
seconds terminate managed sessions; zero stamps remain accepted for legacy peers.

## ZeroMQ transport

Data uses PUB/SUB with two message parts: a two-byte stream-ID topic and the
complete frame. Commands use REQ/REP. A slow command can reply `PENDING` on the
command socket and deliver terminal completion through the data subscription.
Keep both sockets connected.

Bounded queues can drop data under load. ZeroMQ PUB high-watermark drops are not
individually acknowledged, so gap counters cannot give an exact end-to-end loss
count. Transport choice does not provide a hard real-time guarantee.

Loopback is unauthenticated by default. A network-reachable bind requires CURVE
server and authorized-client keys. See [network configuration](configuration.md#connect-over-a-network).

## Version announcement and sample frames

`HELLO` has a 16-byte body: protocol major u16, protocol minor u16, plugin version
u32, library version u32 and reserved u32. Version integers use
`(major << 16) | (minor << 8) | patch` for plugin and library versions.

Legacy 1.0 peers can omit HELLO. Newer minor versions add features while retaining
the version-1 frame header; older clients can skip unfamiliar streams and retain
their existing feature set. Use matching 1.2 peers for metadata, state and
per-stream clock features.

[Sample frames](../tests/golden/v1.0/README.md) illustrate the original stream
payloads. They complement the current packed definitions and do not cover every
protocol 1.2 addition.
