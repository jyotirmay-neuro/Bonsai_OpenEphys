/* libshared/oeconnect/include/oeconnect/frame.h */
#ifndef OEC_FRAME_H
#define OEC_FRAME_H

#include "oeconnect/types.h"

#ifdef __cplusplus
extern "C" {
#endif

/* ---- Frame header (32 B, packed) ---- */
#pragma pack(push, 1)
typedef struct oec_frame_header {
    uint32_t magic;            /* OEC_FRAME_MAGIC */
    uint8_t  version_major;
    uint8_t  version_minor;
    uint16_t stream_id;
    uint32_t payload_len;
    uint64_t sample_index;
    uint64_t host_qpc_ticks;
    uint16_t flags;            /* bit 0 = CONTINUATION, bit 1 = LOST_DATA */
    uint16_t crc16;            /* zero if disabled */
} oec_frame_header_t;
#pragma pack(pop)

/* sizeof must be exactly 32 bytes — static_assert in C11. */
OEC_STATIC_ASSERT(sizeof(oec_frame_header_t) == 32,
                  "oec_frame_header must be 32 bytes packed");

/* Frame flags */
#define OEC_FLAG_CONTINUATION 0x0001u
#define OEC_FLAG_LOST_DATA    0x0002u

/* A frame too large for one slot spans up to this many consecutive slots, the
 * first carrying the header and the rest raw payload (spec §4.3). Beyond that the
 * producer reports ERROR(FRAME_TOO_LARGE) instead. */
#define OEC_MAX_CONTINUATION_SLOTS 4u

/* Stream IDs */
#define OEC_STREAM_RAW_BLOCK       0x0001u
#define OEC_STREAM_FILTERED_BLOCK  0x0002u
#define OEC_STREAM_SPIKE           0x0003u
#define OEC_STREAM_TTL_EVENT       0x0004u
#define OEC_STREAM_SYNC            0x0010u
#define OEC_STREAM_CHANNEL_META    0x0011u
#define OEC_STREAM_STREAM_CLOCK    0x0012u
#define OEC_STREAM_STATE           0x0013u
#define OEC_STREAM_CMD             0x0020u
#define OEC_STREAM_ACK             0x0021u
#define OEC_STREAM_ERROR           0x0022u
#define OEC_STREAM_HELLO           0x0030u

/* ---- Block sub-header (8 B, leads RAW_BLOCK / FILTERED_BLOCK payloads) ---- */
#pragma pack(push, 1)
typedef struct oec_block_subheader {
    uint16_t n_channels;
    uint16_t n_samples;
    uint8_t  dtype;            /* 0 = int16, 1 = float32, 2 = int32 (reserved) */
    uint8_t  source_id;
    uint16_t reserved;
} oec_block_subheader_t;
#pragma pack(pop)

OEC_STATIC_ASSERT(sizeof(oec_block_subheader_t) == 8,
                  "oec_block_subheader must be 8 bytes packed");

#define OEC_DTYPE_INT16   0
#define OEC_DTYPE_FLOAT32 1
#define OEC_DTYPE_INT32   2

/* ---- Command IDs (`CMD.cmd_id`) ---- */
#define OEC_CMD_START_RECORD 0x0001u
#define OEC_CMD_STOP_RECORD  0x0002u
#define OEC_CMD_SET_TTL      0x0003u
#define OEC_CMD_PULSE_TTL    0x0004u
#define OEC_CMD_START_ACQ    0x0005u
#define OEC_CMD_STOP_ACQ     0x0006u
#define OEC_CMD_GET_STATE    0x0007u

/* ---- Wire ACK status codes (distinct from oec_status_t) ---- */
#define OEC_ACK_OK            0u
#define OEC_ACK_PENDING       1u
#define OEC_ACK_COMPLETED     2u
#define OEC_ACK_BUSY          3u
#define OEC_ACK_NOT_SUPPORTED 4u
#define OEC_ACK_BAD_ARG       5u
#define OEC_ACK_TIMEOUT       6u
#define OEC_ACK_INTERNAL      7u

/* ---- SYNC payload (spec §3.1) ----
 * Fixed head, then one oec_stream_meta_t per active stream. The count is derived
 * from payload_len: n = (payload_len - sizeof(oec_sync_head_t)) / sizeof(oec_stream_meta_t).
 * A consumer that only knows the head reads it and ignores the rest, so adding the
 * triples is forward-compatible. */
#pragma pack(push, 1)
typedef struct oec_sync_head {
    uint64_t qpc_freq_hz;
    double   fpga_sample_rate_hz;   /* rate of source_id 0; per-stream rates below */
} oec_sync_head_t;

typedef struct oec_stream_meta {
    uint8_t  source_id;             /* matches block_subheader.source_id */
    uint16_t n_channels;
    double   sample_rate_hz;
} oec_stream_meta_t;
#pragma pack(pop)

OEC_STATIC_ASSERT(sizeof(oec_sync_head_t) == 16, "sync head must be 16 bytes packed");
OEC_STATIC_ASSERT(sizeof(oec_stream_meta_t) == 11, "stream meta must be 11 bytes packed");

/* Bound on streams advertised in one SYNC frame; keeps the producer allocation-free. */
#define OEC_MAX_STREAMS 16

/* v1.2 additive streams. Fixed UTF-8 fields are NUL terminated. Metadata and
 * state snapshots are paged so every frame fits a transport slot. A receiver
 * commits a generation only after every entry in that snapshot is received. */
#pragma pack(push, 1)
typedef struct oec_channel_meta_head {
    uint32_t generation;
    uint8_t source_id;
    uint8_t stream_count;
    uint16_t first_channel;
    uint16_t channel_count;
    uint16_t total_channels;
    uint16_t oe_stream_id;
    double sample_rate_hz;
} oec_channel_meta_head_t;
typedef struct oec_channel_meta_entry {
    uint32_t original_index;
    double bit_volts;
    char name[64];
    char units[16];
} oec_channel_meta_entry_t;
typedef struct oec_stream_clock {
    uint8_t source_id;
    uint16_t acquisition_epoch;
    uint8_t reserved;
    uint32_t block_samples;
    uint64_t qpc_freq_hz;
    double sample_rate_hz;
    uint64_t utc_unix_ns;
} oec_stream_clock_t;
typedef struct oec_state_head {
    uint32_t request_cookie;
    uint32_t generation;
    uint16_t total_nodes;
    uint16_t first_node;
    uint16_t node_count;
    uint8_t acquiring;
    uint8_t recording;
    char board_name[64];
    char prepend[128];
    char parent_directory[512];
} oec_state_head_t;
typedef struct oec_recording_node {
    int32_t node_id;
    int32_t recording_number;
    char directory[512];
} oec_recording_node_t;
#pragma pack(pop)
OEC_STATIC_ASSERT(sizeof(oec_channel_meta_head_t) == 22, "channel metadata head size");
OEC_STATIC_ASSERT(sizeof(oec_channel_meta_entry_t) == 92, "channel metadata entry size");
OEC_STATIC_ASSERT(sizeof(oec_stream_clock_t) == 32, "per-stream clock size");
OEC_STATIC_ASSERT(sizeof(oec_state_head_t) == 720, "state head size");
OEC_STATIC_ASSERT(sizeof(oec_recording_node_t) == 520, "recording node size");
#define OEC_STATE_NODES_PER_PAGE 4

/* ---- ERROR frame codes: the `code_u16` leading an OEC_STREAM_ERROR payload ----
 * The spec names PROTOCOL_VERSION_MISMATCH and FRAME_TOO_LARGE but never assigned
 * them values. Additive and forward-compatible: a receiver must treat an
 * unrecognised code as opaque rather than fail. */
#define OEC_ERR_PROTOCOL_VERSION_MISMATCH 1u
#define OEC_ERR_FRAME_TOO_LARGE           2u
#define OEC_ERR_BAD_MAGIC                 3u
#define OEC_ERR_UNSUPPORTED_BOARD_SDK     4u
#define OEC_ERR_BAD_CRC                   5u

/* ---- Helpers ---- */

/* Fill a header with magic, version, supplied stream_id/payload_len/sample/qpc/flags.
 * crc16 is set to 0 (CRC disabled by default; producer may overwrite).
 */
OEC_API void oec_frame_init(
    oec_frame_header_t *h,
    uint16_t stream_id,
    uint32_t payload_len,
    uint64_t sample_index,
    uint64_t host_qpc_ticks,
    uint16_t flags);

/* Validate magic + version. Returns OEC_OK or an OEC_E_* code. */
OEC_API oec_status_t oec_frame_validate(const oec_frame_header_t *h);

/* Validate a contiguous bounded header + payload. Slot padding is allowed.
 * A zero CRC accepts legacy frames. Returns FRAME_TOO_LARGE on truncation,
 * PARSE on CRC mismatch. Does not access payload before bounding its size. */
OEC_API oec_status_t oec_frame_validate_payload(const void *frame, size_t available_bytes);
/* Seal a bounded contiguous frame with payload CRC (header excluded).
 * A computed zero retains the legacy disabled representation. */
OEC_API oec_status_t oec_frame_finalize(void *frame, size_t available_bytes);

/* CRC-16/CCITT-FALSE over `payload_len` bytes after the header. */
OEC_API uint16_t oec_crc16(const void *data, size_t len);

#ifdef __cplusplus
}
#endif

#endif /* OEC_FRAME_H */
