/* libshared/oeconnect/include/oeconnect/ringbuf.h */
#ifndef OEC_RINGBUF_H
#define OEC_RINGBUF_H

#include "oeconnect/types.h"

#ifdef __cplusplus
extern "C" {
#endif

/* ---- Region header (4 KiB, first thing in the shmem region) ---- */
#pragma pack(push, 8)
typedef struct oec_region_header {
    uint32_t magic;                       /* OEC_REGION_MAGIC */
    uint16_t version_major;
    uint16_t version_minor;
    uint32_t slot_size;
    uint32_t slot_count;
    uint32_t cmd_slot_size;
    uint32_t cmd_slot_count;
    uint32_t ack_slot_size;
    uint32_t ack_slot_count;
    uint32_t _pad0;
    uint64_t producer_heartbeat_ns;
    uint64_t fpga_sample_rate_hz_x1000;
    uint8_t  reserved[4096 - 56];         /* pad to 4 KiB */
} oec_region_header_t;
#pragma pack(pop)

OEC_STATIC_ASSERT(sizeof(oec_region_header_t) == 4096,
                  "region header must be 4 KiB");

/* Atomic access to the naturally aligned liveness stamp. No layout change. */
OEC_API void oec_region_set_heartbeat(oec_region_header_t *header, uint64_t unix_ns);
OEC_API uint64_t oec_region_get_heartbeat(const oec_region_header_t *header);

/* Default sizing (matches spec §5.7) */
#define OEC_DEFAULT_SLOT_SIZE       65536u
#define OEC_DEFAULT_SLOT_COUNT      256u
#define OEC_DEFAULT_CMD_SLOT_SIZE   4096u
#define OEC_DEFAULT_CMD_SLOT_COUNT  64u
#define OEC_DEFAULT_ACK_SLOT_SIZE   4096u
#define OEC_DEFAULT_ACK_SLOT_COUNT  64u

/* ---- Opaque ringbuffer handle (one per direction) ---- */
typedef struct oec_ringbuf oec_ringbuf_t;

/*
 * Compute total bytes a region requires for the given sizing parameters.
 * Layout: header (4 KiB) + (data prod+cons idx, 128 B) + data ring +
 *         (cmd prod+cons idx, 128 B) + cmd ring +
 *         (ack prod+cons idx, 128 B) + ack ring.
 * Returns 0 on overflow / invalid params.
 */
OEC_API size_t oec_region_size(
    uint32_t slot_size, uint32_t slot_count,
    uint32_t cmd_slot_size, uint32_t cmd_slot_count,
    uint32_t ack_slot_size, uint32_t ack_slot_count);

/*
 * Initialise a region (producer side, called once when shm is created).
 * `mem` must point to `oec_region_size(...)` zero-initialised bytes.
 */
OEC_API oec_status_t oec_region_init(
    void *mem, size_t mem_len,
    uint32_t slot_size, uint32_t slot_count,
    uint32_t cmd_slot_size, uint32_t cmd_slot_count,
    uint32_t ack_slot_size, uint32_t ack_slot_count);

/*
 * Validate an existing region (consumer side after mapping).
 * Sets *out_header to a pointer into `mem`.
 */
OEC_API oec_status_t oec_region_open(
    void *mem, size_t mem_len,
    oec_region_header_t **out_header);

/* ---- Per-ring handles. Each handle picks one of {data, cmd, ack}. ---- */
typedef enum oec_ring_kind {
    OEC_RING_DATA = 0,
    OEC_RING_CMD  = 1,
    OEC_RING_ACK  = 2
} oec_ring_kind_t;

OEC_API oec_status_t oec_ringbuf_attach(
    void *region_mem, oec_ring_kind_t kind, oec_ringbuf_t **out);

OEC_API void oec_ringbuf_detach(oec_ringbuf_t *rb);

/* ---- Producer API (wait-free) ---- */

/* Acquire a writable slot. A full ring returns NULL, preserving a slot held
 * by the consumer. The legacy drop_oldest argument enables rejected-write
 * accounting. It no longer permits overwriting unread slots.
 * `*out_slot_size` returns the slot byte size (capacity). */
OEC_API void *oec_ringbuf_acquire(oec_ringbuf_t *rb, int drop_oldest, uint32_t *out_slot_size);

/* Publish the slot most recently acquired (release ordering). */
OEC_API void oec_ringbuf_publish(oec_ringbuf_t *rb);

/* ---- Consumer API (wait-free) ---- */

/* Peek the oldest unconsumed slot. NULL if empty. */
OEC_API const void *oec_ringbuf_peek(oec_ringbuf_t *rb, uint32_t *out_slot_size);

/* Mark the peeked slot consumed (release ordering). */
OEC_API void oec_ringbuf_consume(oec_ringbuf_t *rb);

/* ---- Multi-slot frames (spec §4.3, BIT_CONTINUATION) ---- *
 * A frame larger than slot_size occupies several consecutive slots: the first
 * carries the header, the rest carry raw payload. The consumer must not begin
 * reassembly until every slot has been published, so it needs to see how many
 * slots are pending and to look past the oldest one. */

/* Slots published but not yet consumed. */
OEC_API uint64_t oec_ringbuf_available(const oec_ringbuf_t *rb);

/* Peek the slot `offset` positions after the oldest unconsumed one, without
 * committing to consume it. NULL if fewer than `offset + 1` slots are available. */
OEC_API const void *oec_ringbuf_peek_at(oec_ringbuf_t *rb, uint64_t offset,
                                        uint32_t *out_slot_size);

/* Consume `n` slots at once (release ordering). */
OEC_API void oec_ringbuf_consume_n(oec_ringbuf_t *rb, uint64_t n);

/* Diagnostics. */

/* Legacy ABI name for the number of incoming writes this producer handle
 * rejected on a full ring with drop_oldest enabled. Producer-local count. */
OEC_API uint64_t oec_ringbuf_evictions(const oec_ringbuf_t *rb);

OEC_API uint64_t oec_ringbuf_producer_index(const oec_ringbuf_t *rb);
OEC_API uint64_t oec_ringbuf_consumer_index(const oec_ringbuf_t *rb);

#ifdef __cplusplus
}
#endif

#endif /* OEC_RINGBUF_H */
